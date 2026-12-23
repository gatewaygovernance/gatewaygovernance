using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Agent.Sdk.Identity;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.Prompts;

/// <summary>
/// One prompt version from the store (AR-I02). The version id goes to the LLM gateway and onto every span, so an answer
/// traces to the exact prompt that produced it.
/// </summary>
/// <param name="Name">Prompt name.</param>
/// <param name="Version">Version id.</param>
/// <param name="Text">Prompt text.</param>
/// <param name="Sha256">SHA-256 of the text (hex), as the store published it.</param>
public sealed record PromptVersion(string Name, string Version, string Text, string Sha256)
{
    /// <summary>The value of the prompt-version header: <c>name@version</c>.</summary>
    public string Reference => $"{Name}@{Version}";

    /// <summary>
    /// Whether the text matches its published hash.
    /// </summary>
    /// <returns><c>true</c> when intact.</returns>
    public bool IsIntact() => string.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text))), Sha256, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The control-plane prompt store. Prompts are resolved at run time by name and label, never compiled into the agent,
/// so a new approved version reaches running agents without a deploy.
/// </summary>
public interface IPromptStore
{
    /// <summary>
    /// Resolves a prompt.
    /// </summary>
    /// <param name="name">Prompt name.</param>
    /// <param name="label">Label (e.g. <c>current</c>); the store maps it to a version.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The prompt version.</returns>
    /// <exception cref="PromptUnavailableException">When the prompt cannot be resolved or fails its integrity check.</exception>
    Task<PromptVersion> GetAsync(string name, string label, CancellationToken cancellationToken);
}

/// <summary>
/// Raised when no intact prompt can be obtained; the turn fails rather than run on an unknown prompt.
/// </summary>
/// <param name="message">Message.</param>
/// <param name="inner">Underlying failure.</param>
public sealed class PromptUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Where prompts come from, bound from <c>PromptStore</c>.
/// </summary>
public sealed class PromptStoreOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "PromptStore";

    /// <summary>
    /// The store's base URL. Its contract is small and vendor neutral:
    /// <c>GET {Endpoint}/v1/prompts/{name}/labels/{label}</c> returns <c>{name, version, text, sha256}</c>.
    /// </summary>
    public Uri? Endpoint { get; set; }

    /// <summary>Scope of the agent's token for the store.</summary>
    public string Scope { get; set; } = string.Empty;

    /// <summary>
    /// A directory of prompt files (<c>{name}.{label}.json</c> in the same shape), for local development and tests
    /// only; used when no endpoint is set.
    /// </summary>
    public string? Directory { get; set; }

    /// <summary>How long a resolved version is reused before the label is resolved again.</summary>
    public TimeSpan CacheFor { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Checks the settings. The published hash travels with the text, so it detects corruption, not a party that can
    /// rewrite the response; outside Development the store is therefore reached over HTTPS only.
    /// </summary>
    /// <param name="isDevelopment">Whether a directory or plain HTTP is tolerated (Development only).</param>
    /// <exception cref="InvalidOperationException">When the endpoint is missing, not absolute, or not HTTPS outside Development.</exception>
    public void Validate(bool isDevelopment)
    {
        if (Endpoint is null)
        {
            if (!isDevelopment) throw Invalid("Endpoint is required outside Development (AR-I02)");
            return;
        }

        if (!Endpoint.IsAbsoluteUri) throw Invalid("Endpoint must be an absolute URL");
        if (Endpoint.Scheme != Uri.UriSchemeHttps && !isDevelopment) throw Invalid("Endpoint must use HTTPS");
    }

    /// <summary>
    /// Creates a configuration error.
    /// </summary>
    private static InvalidOperationException Invalid(string problem) => new($"{SectionName}: {problem}.");
}

/// <summary>
/// Resolves prompts from the store's HTTP API with the agent's workload token, or from a directory in development, and
/// caches each label briefly. A version whose text does not match its hash is refused; a stale cached version is used
/// only until it expires.
/// </summary>
/// <param name="options">Store settings.</param>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="credential">The agent's credential.</param>
/// <param name="clock">Time source.</param>
public sealed class PromptStoreClient(IOptions<PromptStoreOptions> options, IHttpClientFactory httpClients, IAgentCredential credential, TimeProvider clock) : IPromptStore
{
    /// <summary>Named HTTP client for the store.</summary>
    public const string ClientName = "prompt-store";

    private readonly ConcurrentDictionary<string, (PromptVersion Prompt, DateTimeOffset Expiry)> _cache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<PromptVersion> GetAsync(string name, string label, CancellationToken cancellationToken)
    {
        var key = $"{name}/{label}";
        if (_cache.TryGetValue(key, out var cached) && cached.Expiry > clock.GetUtcNow()) return cached.Prompt;

        PromptVersion? prompt;
        try
        {
            prompt = options.Value.Endpoint is { } endpoint ? await FetchAsync(endpoint, name, label, cancellationToken) : await ReadAsync(name, label, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or AgentIdentityUnavailableException)
        {
            throw new PromptUnavailableException($"Prompt '{name}' ({label}) is unavailable.", ex);
        }

        if (prompt is null || prompt.Name != name) throw new PromptUnavailableException($"Prompt '{name}' ({label}) was not found.");
        if (!prompt.IsIntact()) throw new PromptUnavailableException($"Prompt '{prompt.Reference}' does not match its published hash.");
        _cache[key] = (prompt, clock.GetUtcNow() + options.Value.CacheFor);
        return prompt;
    }

    /// <summary>
    /// Reads a prompt from the store's API.
    /// </summary>
    private async Task<PromptVersion?> FetchAsync(Uri endpoint, string name, string label, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, $"v1/prompts/{Uri.EscapeDataString(name)}/labels/{Uri.EscapeDataString(label)}"));
        request.Headers.Authorization = new("Bearer", await credential.GetTokenAsync(options.Value.Scope, cancellationToken));
        using var response = await httpClients.CreateClient(ClientName).SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync<StoredPrompt>(cancellationToken))?.ToVersion() : null;
    }

    /// <summary>
    /// Reads a prompt from the development directory.
    /// </summary>
    private async Task<PromptVersion?> ReadAsync(string name, string label, CancellationToken cancellationToken)
    {
        var path = Path.Combine(options.Value.Directory ?? throw new PromptUnavailableException("PromptStore needs an Endpoint, or a Directory in development."), $"{name}.{label}.json");
        if (!File.Exists(path)) return null;
        await using var file = File.OpenRead(path);
        return (await System.Text.Json.JsonSerializer.DeserializeAsync<StoredPrompt>(file, cancellationToken: cancellationToken))?.ToVersion();
    }

    /// <summary>
    /// The store's wire shape.
    /// </summary>
    private sealed record StoredPrompt(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("sha256")] string Sha256)
    {
        /// <summary>
        /// Converts to a prompt version.
        /// </summary>
        public PromptVersion ToVersion() => new(Name, Version, Text, Sha256);
    }
}
