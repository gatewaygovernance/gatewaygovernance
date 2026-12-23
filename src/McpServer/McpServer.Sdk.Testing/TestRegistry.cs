using System.Collections.Concurrent;
using McpServer.Sdk.Governance;
using Platform.Policy;
using Platform.Policy.Client;

namespace McpServer.Sdk.Testing;

/// <summary>
/// The registry as a connector sees it in tests: effective policies (access contracts) by agent principal. Build one
/// from the connector's own catalog with <see cref="Contract"/>, then change it to exercise a refusal.
/// </summary>
public sealed class TestRegistry : IPolicySource
{
    private readonly ConcurrentDictionary<string, EffectivePolicyDto> _policies = new(StringComparer.Ordinal);

    /// <summary>When set, the registry is unreachable.</summary>
    public bool Down { get; set; }

    /// <summary>
    /// Registers or replaces an agent's policy.
    /// </summary>
    /// <param name="policy">Policy.</param>
    public void Register(EffectivePolicyDto policy) => _policies[policy.PrincipalId] = policy;

    /// <summary>
    /// Removes an agent.
    /// </summary>
    /// <param name="principalId">Agent principal.</param>
    public void Remove(string principalId) => _policies.TryRemove(principalId, out _);

    /// <inheritdoc />
    public Task<EffectivePolicyDto?> FetchAsync(string principalId, CancellationToken cancellationToken) =>
        Down ? throw new PolicyUnavailableException("The test registry is down.") : Task.FromResult(_policies.GetValueOrDefault(principalId));

    /// <summary>
    /// Builds an active agent's policy that grants every tool of the connector to the given personas, with the
    /// catalog entries the connector registered (attested, pinned hashes and scopes).
    /// </summary>
    /// <param name="principal">Agent principal.</param>
    /// <param name="options">Connector options.</param>
    /// <param name="catalog">The connector's tools.</param>
    /// <param name="personas">Personas and their audiences.</param>
    /// <param name="sensitiveCategories">Sensitive categories the registry derives for every tool.</param>
    /// <param name="context">Governed prompts and resources, granted like the tools.</param>
    /// <returns>The policy.</returns>
    public static EffectivePolicyDto Contract(
        string principal,
        ConnectorOptions options,
        ToolCatalog catalog,
        IReadOnlyDictionary<string, string> personas,
        IReadOnlyList<string>? sensitiveCategories = null,
        ContextCatalog? context = null)
    {
        var tools = catalog.Tools.Select(t => new CatalogToolDto(
            t.Name, t.Description, t.InputSchema.ToJsonString(), t.OutputSchema.ToJsonString(), t.Governance.DataClasses, sensitiveCategories ?? [],
            t.Governance.RequiredScope, Attested: true, t.ManifestHash, Writes: t.Governance.Writes, Idempotent: t.Governance.Idempotent)).ToList();
        var prompts = (context?.Prompts ?? []).Select(p => new CatalogPromptDto(
            p.Name, p.Description, [.. p.Arguments.Select(a => new PromptArgumentDto(a.Name, a.Description, a.Required))], p.DataClasses, sensitiveCategories ?? [],
            p.RequiredScope, Attested: true, p.ManifestHash)).ToList();
        var resources = (context?.Resources ?? []).Select(r => new CatalogResourceDto(
            r.Name, r.Uri, r.UriTemplate, r.Description, r.MimeType, r.DataClasses, sensitiveCategories ?? [], r.RequiredScope, Attested: true, r.ManifestHash)).ToList();
        var server = new CatalogServerDto(
            options.Key, options.Name, options.Endpoint, options.Version, options.Audience, options.Forwarding, sensitiveCategories is { Count: > 0 }, tools, prompts, resources);
        var grants = personas.Keys.SelectMany(persona =>
            tools.Select(t => new PolicyGrantDto(persona, options.Key, t.Name, t.DataClasses, null))
                .Concat(prompts.Select(p => new PolicyGrantDto(persona, options.Key, p.Name, p.DataClasses, null, Kind: CapabilityKinds.Prompt)))
                .Concat(resources.Select(r => new PolicyGrantDto(persona, options.Key, r.Name, r.DataClasses, null, Kind: CapabilityKinds.Resource)))).ToList();
        return new EffectivePolicyDto(
            Guid.NewGuid(), principal, principal, "active", options.Environment, principal, Guid.NewGuid(), Guid.NewGuid(), 1, null, grants, [server],
            Personas: [.. personas.Select(p => new PolicyPersonaDto(p.Key, null, 1, null, p.Value))]);
    }
}
