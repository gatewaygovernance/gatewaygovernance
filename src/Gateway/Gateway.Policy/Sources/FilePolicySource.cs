using Gateway.Core.Integrations;
using Microsoft.Extensions.Options;
using Platform.Policy;
using Platform.Policy.Client;
using Platform.Policy.Client.Files;

namespace Gateway.Policy.Sources;

/// <summary>
/// Policy from a static file (<c>Integrations:Policy: file</c>): enforcement without the AI Registry's governance
/// (approvals, lifecycle, attestation, reconciliation). The file is read and validated once; a change is a reviewed
/// rollout, like the controls file.
/// </summary>
public sealed class FilePolicySource : IPolicySource
{
    private readonly IReadOnlyDictionary<string, EffectivePolicyDto> _policies;

    /// <summary>
    /// Loads the configured file.
    /// </summary>
    /// <param name="integrations">Integration settings (policy file path).</param>
    /// <exception cref="InvalidOperationException">When the file is missing or invalid.</exception>
    public FilePolicySource(IOptions<GatewayIntegrations> integrations)
    {
        var path = integrations.Value.PolicyFile
                   ?? throw new InvalidOperationException($"{GatewayIntegrations.SectionName}:{nameof(GatewayIntegrations.PolicyFile)} is required with Policy: file.");
        if (!File.Exists(path)) throw new InvalidOperationException($"Policy file '{path}' does not exist.");
        _policies = PolicyFileCompiler.Compile(File.ReadAllText(path), path);
    }

    /// <summary>Number of agent identities in the file.</summary>
    public int Count => _policies.Count;

    /// <inheritdoc />
    public Task<EffectivePolicyDto?> FetchAsync(string principalId, CancellationToken cancellationToken) =>
        Task.FromResult(_policies.GetValueOrDefault(principalId));
}
