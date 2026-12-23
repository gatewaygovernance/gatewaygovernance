using Platform.Policy;

namespace Gateway.Policy.Authorization;

/// <summary>
/// A tool as exposed to one agent and persona, with the grant and catalog entry that authorize it.
/// </summary>
/// <param name="ExposedName">Name the agent sees (the original name, or <c>{server}__{tool}</c> on collision).</param>
/// <param name="Server">Catalog server hosting the tool.</param>
/// <param name="Tool">Pinned catalog tool definition.</param>
/// <param name="Grant">The grant that permits it.</param>
public sealed record ExposedTool(string ExposedName, CatalogServerDto Server, CatalogToolDto Tool, PolicyGrantDto Grant);

/// <summary>
/// The agent's view of tools (MG-F02), under the rules of <see cref="GrantedCapabilities"/>.
/// </summary>
public sealed class ToolView
{
    /// <summary>Separator between server key and tool name for colliding names.</summary>
    public const string NamespaceSeparator = GrantedCapabilities.NamespaceSeparator;

    private readonly IReadOnlyDictionary<string, ExposedTool> _tools;

    /// <summary>
    /// Builds the view.
    /// </summary>
    /// <param name="policy">Effective policy.</param>
    /// <param name="persona">Caller persona from the subject token, or <c>null</c> (sees nothing).</param>
    /// <param name="now">Evaluation time; grants past their own expiry (break-glass) are excluded even if cached.</param>
    public ToolView(EffectivePolicyDto policy, string? persona, DateTimeOffset now)
    {
        var granted = GrantedCapabilities.Resolve(policy, persona, now, CapabilityKinds.Tool, s => s.Tools);
        _tools = GrantedCapabilities.ByExposedName(granted)
            .ToDictionary(p => p.Key, p => new ExposedTool(p.Key, p.Value.Server, p.Value.Entry, p.Value.Grant), StringComparer.Ordinal);
    }

    /// <summary>Exposed tools, ordered by name.</summary>
    public IEnumerable<ExposedTool> Tools => _tools.Values.OrderBy(t => t.ExposedName, StringComparer.Ordinal);

    /// <summary>
    /// Finds a tool by its exposed name.
    /// </summary>
    /// <param name="exposedName">Name as seen by the agent.</param>
    /// <returns>The tool, or <c>null</c> when not in the view.</returns>
    public ExposedTool? Find(string exposedName) => _tools.GetValueOrDefault(exposedName);
}
