using Platform.Security.Mcp;
using Platform.Policy;

namespace Gateway.Policy.Authorization;

/// <summary>
/// The agent's view of prompts, under the rules of <see cref="GrantedCapabilities"/>.
/// </summary>
public sealed class PromptView
{
    private readonly IReadOnlyDictionary<string, Granted<CatalogPromptDto>> _prompts;

    /// <summary>
    /// Builds the view.
    /// </summary>
    /// <param name="policy">Effective policy.</param>
    /// <param name="persona">Caller persona.</param>
    /// <param name="now">Evaluation time.</param>
    public PromptView(EffectivePolicyDto policy, string? persona, DateTimeOffset now) =>
        _prompts = GrantedCapabilities.ByExposedName(GrantedCapabilities.Resolve(policy, persona, now, CapabilityKinds.Prompt, s => s.PromptList));

    /// <summary>Exposed prompts by exposed name, ordered.</summary>
    public IEnumerable<KeyValuePair<string, Granted<CatalogPromptDto>>> Prompts => _prompts.OrderBy(p => p.Key, StringComparer.Ordinal);

    /// <summary>
    /// Finds a prompt by its exposed name.
    /// </summary>
    /// <param name="exposedName">Name as seen by the agent.</param>
    /// <returns>The prompt, or <c>null</c>.</returns>
    public Granted<CatalogPromptDto>? Find(string exposedName) => _prompts.GetValueOrDefault(exposedName);
}

/// <summary>
/// The agent's view of resources, under the rules of <see cref="GrantedCapabilities"/>. Resources are addressed by URI,
/// not by name: a URI is readable only when it equals a granted static resource or is a safe expansion of a granted
/// template (<see cref="UriTemplates"/>). A URI that more than one granted entry could serve is refused rather than
/// guessed.
/// </summary>
public sealed class ResourceView
{
    private readonly IReadOnlyList<Granted<CatalogResourceDto>> _resources;

    /// <summary>
    /// Builds the view.
    /// </summary>
    /// <param name="policy">Effective policy.</param>
    /// <param name="persona">Caller persona.</param>
    /// <param name="now">Evaluation time.</param>
    public ResourceView(EffectivePolicyDto policy, string? persona, DateTimeOffset now) =>
        _resources = GrantedCapabilities.Resolve(policy, persona, now, CapabilityKinds.Resource, s => s.ResourceList);

    /// <summary>Granted static resources, ordered by URI.</summary>
    public IEnumerable<Granted<CatalogResourceDto>> Static => _resources.Where(r => r.Entry.Uri is not null).OrderBy(r => r.Entry.Uri, StringComparer.Ordinal);

    /// <summary>Granted resource templates, ordered by template.</summary>
    public IEnumerable<Granted<CatalogResourceDto>> Templates => _resources.Where(r => r.Entry.UriTemplate is not null).OrderBy(r => r.Entry.UriTemplate, StringComparer.Ordinal);

    /// <summary>
    /// Finds the granted resource that serves a URI.
    /// </summary>
    /// <param name="uri">Requested URI.</param>
    /// <returns>The resource, or <c>null</c> when no single granted entry covers the URI.</returns>
    public Granted<CatalogResourceDto>? Match(string uri)
    {
        var exact = _resources.Where(r => r.Entry.Uri == uri).ToList();
        if (exact.Count > 0) return exact.Count == 1 ? exact[0] : null;

        var templated = _resources.Where(r => r.Entry.UriTemplate is { } template && UriTemplates.Matches(template, uri)).ToList();
        return templated.Count == 1 ? templated[0] : null;
    }

    /// <summary>
    /// Whether a URI is covered by a specific granted entry (contents a server returns must stay within the entry read).
    /// </summary>
    /// <param name="entry">Authorized entry.</param>
    /// <param name="uri">URI of returned content.</param>
    /// <returns><c>true</c> when covered.</returns>
    public static bool Covers(CatalogResourceDto entry, string uri) =>
        entry.Uri is { } fixedUri ? fixedUri == uri : entry.UriTemplate is { } template && UriTemplates.Matches(template, uri);
}
