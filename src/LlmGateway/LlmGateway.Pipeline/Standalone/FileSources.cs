using System.Text.Json;
using System.Text.RegularExpressions;
using LlmGateway.Pipeline.Credentials;
using LlmGateway.Pipeline.Routing;
using Microsoft.Extensions.Options;
using Platform.Configuration;
using Platform.Controls.Reporting;
using Platform.Policy;
using Platform.Policy.Client;
using Platform.Policy.Client.Files;

namespace LlmGateway.Pipeline.Standalone;

/// <summary>
/// Policy and model allowlists from the ADR-0011 policy file (<c>Integrations:Policy: file</c>), whose agents list the
/// models they may route to. This is enforcement without governance: approvals, vendor-agreement checks and
/// lifecycle exist only with the registry. The file is read and validated once; a change is a reviewed rollout.
/// </summary>
public sealed class FilePolicySource : IPolicySource, IModelAllowlistSource
{
    private readonly CompiledPolicyFile _file;

    /// <summary>
    /// Loads the configured file.
    /// </summary>
    /// <param name="integrations">Integration settings.</param>
    /// <exception cref="InvalidOperationException">When the file is missing or invalid.</exception>
    public FilePolicySource(IOptions<LlmIntegrations> integrations)
    {
        var path = integrations.Value.PolicyFile ?? throw new InvalidOperationException("Integrations:PolicyFile is required with Policy: file.");
        if (!File.Exists(path)) throw new InvalidOperationException($"Policy file '{path}' does not exist.");
        _file = PolicyFileCompiler.Read(File.ReadAllText(path), path);
    }

    /// <inheritdoc />
    public Task<EffectivePolicyDto?> FetchAsync(string principalId, CancellationToken cancellationToken) =>
        Task.FromResult(_file.Policies.GetValueOrDefault(principalId));

    /// <inheritdoc />
    Task<ModelAllowlist> IModelAllowlistSource.FetchAsync(string principalId, CancellationToken cancellationToken) =>
        Task.FromResult(_file.Models.GetValueOrDefault(principalId) ?? new ModelAllowlist(principalId, []));
}

/// <summary>
/// One key in the key file: its SHA-256 and the identity it stands for. The file never holds keys.
/// </summary>
/// <param name="Sha256">Lower-case hex SHA-256 of the key.</param>
/// <param name="PrincipalId">Agent identity principal.</param>
/// <param name="AgentId">Agent id, when the policy file sets one.</param>
/// <param name="Environment">Environment the key is for.</param>
/// <param name="Expires">Expiry.</param>
public sealed record KeyFileEntry(string? Sha256, string? PrincipalId, Guid? AgentId, string? Environment, DateTimeOffset? Expires);

/// <summary>
/// The key file's shape.
/// </summary>
/// <param name="Keys">Keys.</param>
public sealed record KeyFile(IReadOnlyList<KeyFileEntry>? Keys);

/// <summary>
/// Virtual keys from a mounted file of key hashes (<c>Integrations:Credentials: file</c>), in the shape of the
/// registry's introspection result. Every entry needs a hash, a principal, an environment and an expiry no more than
/// 90 days out, as the registry would issue.
/// </summary>
public sealed partial class FileVirtualKeyValidator : IVirtualKeyValidator
{
    /// <summary>Longest a key may live, as the registry issues keys.</summary>
    public const int MaxLifetimeDays = 90;

    private readonly IReadOnlyDictionary<string, KeyFileEntry> _keys;
    private readonly TimeProvider _clock;

    /// <summary>
    /// Loads the configured file.
    /// </summary>
    /// <param name="integrations">Integration settings.</param>
    /// <param name="clock">Clock.</param>
    /// <exception cref="InvalidOperationException">When the file is missing or invalid.</exception>
    public FileVirtualKeyValidator(IOptions<LlmIntegrations> integrations, TimeProvider clock)
    {
        _clock = clock;
        var path = integrations.Value.CredentialsFile ?? throw new InvalidOperationException("Integrations:CredentialsFile is required with Credentials: file.");
        if (!File.Exists(path)) throw new InvalidOperationException($"Key file '{path}' does not exist.");
        var file = YamlJson.Parse(File.ReadAllText(path), path).Deserialize<KeyFile>(JsonSerializerOptions.Web) ?? new KeyFile([]);
        var errors = new List<string>();
        var keys = new Dictionary<string, KeyFileEntry>(StringComparer.Ordinal);
        foreach (var (entry, index) in (file.Keys ?? []).Select((k, i) => (k, i)))
        {
            if (entry.Sha256 is not { } hash || !Sha256Pattern().IsMatch(hash)) errors.Add($"keys[{index}]: sha256 must be 64 lower-case hex characters.");
            else if (string.IsNullOrWhiteSpace(entry.PrincipalId) || string.IsNullOrWhiteSpace(entry.Environment) || entry.Expires is null) errors.Add($"keys[{index}]: principalId, environment and expires are required.");
            else if (entry.Expires > clock.GetUtcNow().AddDays(MaxLifetimeDays)) errors.Add($"keys[{index}]: expires more than {MaxLifetimeDays} days out.");
            else if (!keys.TryAdd(hash, entry)) errors.Add($"keys[{index}]: the hash is listed more than once.");
        }

        if (errors.Count > 0) throw new InvalidOperationException($"Key file '{path}' is invalid: {string.Join(" ", errors)}");
        _keys = keys;
    }

    /// <inheritdoc />
    public Task<CredentialIntrospection> IntrospectAsync(string key, CancellationToken cancellationToken)
    {
        if (!_keys.TryGetValue(VirtualKey.Hash(key), out var entry) || entry.Expires <= _clock.GetUtcNow()) return Task.FromResult(CredentialIntrospection.Inactive);
        return Task.FromResult(new CredentialIntrospection(true, entry.AgentId, null, entry.PrincipalId, entry.Environment, entry.Expires));
    }

    /// <summary>A SHA-256 in lower-case hex.</summary>
    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();
}

/// <summary>
/// Says in the controls report when the gateway runs without the registry's governance.
/// </summary>
/// <param name="integrations">Integration settings.</param>
public sealed class StandaloneWarnings(IOptions<LlmIntegrations> integrations) : IControlsWarningSource
{
    /// <inheritdoc />
    public IEnumerable<string> Warnings(DateTimeOffset now)
    {
        if (integrations.Value.Policy == LlmIntegrations.File)
        {
            yield return "Integrations:Policy is file: policy and model allowlists are enforced without governance; approvals, vendor-agreement checks and lifecycle exist only with the registry.";
        }

        if (integrations.Value.Credentials == LlmIntegrations.File)
        {
            yield return "Integrations:Credentials is file: virtual keys are not revocable through the registry; remove a key's hash from the file to revoke it.";
        }
    }
}
