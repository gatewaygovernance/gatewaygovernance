using System.Text.RegularExpressions;

namespace LlmGateway.Pipeline.Routing;

/// <summary>
/// One provider binding (an entry of <c>bindings</c> in <c>config/llm-gateway/providers.yaml</c>, ADR-0017 decision 3):
/// a provider deployment that serves one catalog model version, with the gateway's own credential, limits and prices.
/// </summary>
public sealed partial class ProviderBinding
{
    /// <summary>Registry model catalog key.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Catalog version this binding serves.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Adapter (<c>openai-compatible</c>, <c>anthropic</c>).</summary>
    public string Adapter { get; set; } = string.Empty;

    /// <summary>Provider base URL, e.g. <c>https://models.example/v1</c>.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>Model id sent to the provider.</summary>
    public string UpstreamModel { get; set; } = string.Empty;

    /// <summary>Region, distinguishing failover bindings of the same model version.</summary>
    public string? Region { get; set; }

    /// <summary>The gateway's credential for this provider; <c>null</c> for a server that needs none.</summary>
    public BindingCredential? Credential { get; set; }

    /// <summary>Query parameters added to every call (e.g. Azure OpenAI <c>api-version</c>).</summary>
    public Dictionary<string, string> Query { get; set; } = [];

    /// <summary>Path of the chat endpoint below <see cref="Endpoint"/>; the adapter's default when empty.</summary>
    public string? ChatPath { get; set; }

    /// <summary>Path of the embeddings endpoint below <see cref="Endpoint"/>; the adapter's default when empty.</summary>
    public string? EmbeddingsPath { get; set; }

    /// <summary>Non-text content types this binding accepts where uninspectable-content is lowered for the model.</summary>
    public List<string> Modalities { get; set; } = [];

    /// <summary>Token limits.</summary>
    public BindingLimits Limits { get; set; } = new();

    /// <summary>Prices, for spend budgets and cost reporting.</summary>
    public BindingPricing? Pricing { get; set; }

    /// <summary>Provider timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(120);

    /// <summary>Identifies the binding in audit and logs: adapter, then region when set.</summary>
    public string Name => Region is { Length: > 0 } ? $"{Adapter}/{Region}" : Adapter;

    /// <summary>
    /// Returns the problems with this binding.
    /// </summary>
    /// <param name="path">Configuration path, for messages.</param>
    /// <param name="adapters">Known adapters.</param>
    /// <param name="allowInsecure">Whether <c>http</c> endpoints are accepted.</param>
    /// <returns>Problems; empty when valid.</returns>
    public IEnumerable<string> Problems(string path, IReadOnlySet<string> adapters, bool allowInsecure)
    {
        if (string.IsNullOrWhiteSpace(Model)) yield return $"{path}: model is required.";
        if (string.IsNullOrWhiteSpace(Version)) yield return $"{path}: version is required.";
        if (string.IsNullOrWhiteSpace(UpstreamModel)) yield return $"{path}: upstreamModel is required.";
        if (!adapters.Contains(Adapter)) yield return $"{path}: adapter '{Adapter}' is not one of {string.Join(", ", adapters.Order(StringComparer.Ordinal))}.";
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpoint) || (endpoint.Scheme != Uri.UriSchemeHttps && !(allowInsecure && endpoint.Scheme == Uri.UriSchemeHttp)))
        {
            yield return $"{path}: endpoint must be an absolute https URL.";
        }

        if (Credential is { Scope: { } scope } entra)
        {
            if (entra.SecretRef is not null) yield return $"{path}: credential has both secretRef and scope; use one.";
            if (!BindingCredential.AzureAiScopes.Contains(scope)) yield return $"{path}: credential.scope must be one of {string.Join(", ", BindingCredential.AzureAiScopes)}.";
            if (endpoint is not null && !BindingCredential.IsAzureAiHost(endpoint.Host)) yield return $"{path}: a credential.scope binding must have an Azure AI endpoint ({string.Join(", ", BindingCredential.AzureAiHostSuffixes)}), so the gateway's token goes nowhere else.";
        }
        else if (Credential is { } credential && !SecretRefPattern().IsMatch(credential.SecretRef ?? string.Empty))
        {
            yield return $"{path}: credential.secretRef must be a mounted secret name (letters, digits, '.', '_', '-').";
        }

        if (Limits.MaxOutputTokens < 1 || Limits.DefaultMaxOutputTokens < 1 || Limits.DefaultMaxOutputTokens > Limits.MaxOutputTokens)
        {
            yield return $"{path}: limits need 1 <= defaultMaxOutputTokens <= maxOutputTokens.";
        }

        if (Timeout <= TimeSpan.Zero) yield return $"{path}: timeout must be positive.";
    }

    /// <summary>Accepted secret names: no path separators, so a binding cannot read outside the secrets directory.</summary>
    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex SecretRefPattern();
}

/// <summary>
/// The credential the gateway presents to a provider. Agents never see it, and their own credential is never
/// forwarded (ADR-0017 decision 3).
/// </summary>
public sealed class BindingCredential
{
    /// <summary>Token scopes a binding may request: Azure OpenAI and Azure AI services.</summary>
    public static readonly IReadOnlySet<string> AzureAiScopes = new HashSet<string>(StringComparer.Ordinal)
    {
        "https://cognitiveservices.azure.com/.default",
        "https://ai.azure.com/.default",
    };

    /// <summary>Endpoint host suffixes a token-authenticated binding may send to.</summary>
    public static readonly IReadOnlyList<string> AzureAiHostSuffixes = [".openai.azure.com", ".cognitiveservices.azure.com", ".services.ai.azure.com"];

    /// <summary>Mounted secret holding the provider key.</summary>
    public string? SecretRef { get; set; }

    /// <summary>
    /// Microsoft Entra scope: the gateway presents its own workload identity's token (as <c>Bearer</c> in
    /// <see cref="Header"/>) instead of a key. Only Azure AI scopes and endpoints are accepted.
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>
    /// Whether the host is an Azure AI endpoint.
    /// </summary>
    /// <param name="host">Endpoint host.</param>
    /// <returns><c>true</c> for an Azure AI host.</returns>
    public static bool IsAzureAiHost(string host) => AzureAiHostSuffixes.Any(s => host.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>Header carrying it.</summary>
    public string Header { get; set; } = "Authorization";

    /// <summary>Scheme prefixed to the secret (<c>Bearer</c>); none when empty.</summary>
    public string? Scheme { get; set; } = "Bearer";
}

/// <summary>
/// Token limits of a binding.
/// </summary>
public sealed class BindingLimits
{
    /// <summary>Largest estimated input accepted.</summary>
    public int MaxInputTokens { get; set; } = 128_000;

    /// <summary>Output limit for a request that sets none.</summary>
    public int DefaultMaxOutputTokens { get; set; } = 2048;

    /// <summary>Largest output limit a request may set.</summary>
    public int MaxOutputTokens { get; set; } = 8192;
}

/// <summary>
/// Prices per million tokens, in one currency. The gateway does no currency conversion (ADR-0017 decision 6).
/// </summary>
public sealed class BindingPricing
{
    /// <summary>ISO currency code.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Price per million input tokens.</summary>
    public decimal InputPer1M { get; set; }

    /// <summary>Price per million output tokens.</summary>
    public decimal OutputPer1M { get; set; }

    /// <summary>Price per million cached input tokens; the input price when unset.</summary>
    public decimal? CachedInputPer1M { get; set; }
}
