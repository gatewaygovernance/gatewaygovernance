using Registry.Domain.Common;

namespace Registry.Domain.Catalog;

/// <summary>
/// What a server or agent is built on (approved-server-stack, MS-F07, ADR-0013 decision 2; AR-F01, ADR-0016 decision 8), as declared
/// in its registration. For an agent, the scaffold is its agent framework version.
/// </summary>
/// <param name="SdkName">MCP SDK name, e.g. <c>modelcontextprotocol-csharp</c>.</param>
/// <param name="SdkVersion">SDK version.</param>
/// <param name="ScaffoldVersion">Internal scaffold or template version, if any.</param>
/// <param name="ProtocolVersion">MCP protocol revision the server speaks, e.g. <c>2026-07-28</c>.</param>
public sealed record ServerStack(string? SdkName, string? SdkVersion, string? ScaffoldVersion, string? ProtocolVersion);

/// <summary>
/// An SDK the approved-stack policy allows.
/// </summary>
/// <param name="Name">SDK name.</param>
/// <param name="MinVersion">Lowest approved version.</param>
/// <param name="SupportedUntil">Last day of its support window, if limited.</param>
public sealed record ApprovedSdk(string Name, string MinVersion, DateOnly? SupportedUntil);

/// <summary>
/// The approved-stack policy (ADR-0013 decision 2), from <c>config/approved-stack.yaml</c>.
/// </summary>
/// <param name="EffectiveFrom">The ADR date: servers first registered before it are legacy.</param>
/// <param name="LegacySunset">Legacy servers are admitted until this day; <c>null</c> admits them indefinitely.</param>
/// <param name="ProtocolVersions">MCP revisions the gateways negotiate; anything else is always refused.</param>
/// <param name="Sdks">Approved SDKs.</param>
/// <param name="ScaffoldMinVersion">Lowest approved scaffold version; <c>null</c> when scaffolds are not governed.</param>
/// <param name="AgentSdks">SDKs approved for agent runtimes (ADR-0016 decision 8).</param>
/// <param name="ScaffoldRequired">Whether servers must declare a scaffold version (MS-06, ADR-0020): built from the approved scaffold.</param>
public sealed record ApprovedStackPolicy(
    DateOnly EffectiveFrom, DateOnly? LegacySunset, IReadOnlyList<string> ProtocolVersions, IReadOnlyList<ApprovedSdk> Sdks, string? ScaffoldMinVersion,
    IReadOnlyList<ApprovedSdk>? AgentSdks = null, bool ScaffoldRequired = false)
{
    /// <summary>
    /// Validates the policy.
    /// </summary>
    /// <returns>Problems; empty when valid.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (ProtocolVersions.Count == 0) errors.Add("protocolVersions must list at least one MCP revision.");
        if (LegacySunset < EffectiveFrom) errors.Add("legacySunset must not be before effectiveFrom.");
        foreach (var sdk in Sdks.Concat(AgentSdks ?? []).Where(s => !SemanticVersion.TryParse(s.MinVersion, out _))) errors.Add($"SDK '{sdk.Name}' minVersion '{sdk.MinVersion}' is not a semantic version.");
        foreach (var duplicate in Sdks.GroupBy(s => s.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)) errors.Add($"SDK '{duplicate.Key}' is listed more than once.");
        foreach (var duplicate in (AgentSdks ?? []).GroupBy(s => s.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)) errors.Add($"Agent SDK '{duplicate.Key}' is listed more than once.");
        if (ScaffoldMinVersion is { } scaffold && !SemanticVersion.TryParse(scaffold, out _)) errors.Add($"scaffolds.minVersion '{scaffold}' is not a semantic version.");
        if (ScaffoldRequired && ScaffoldMinVersion is null) errors.Add("scaffolds.required needs scaffolds.minVersion.");
        return errors;
    }

    /// <summary>
    /// Evaluates a server's declared stack.
    /// </summary>
    /// <param name="stack">Declared stack, or <c>null</c>.</param>
    /// <param name="firstRegisteredAt">When the server was first registered.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>The result and its reasons.</returns>
    public StackConformance Evaluate(ServerStack? stack, DateTimeOffset firstRegisteredAt, DateTimeOffset now) =>
        Evaluate(stack, firstRegisteredAt, now, Sdks, ScaffoldMinVersion, ScaffoldRequired);

    /// <summary>
    /// Evaluates an agent's declared runtime against the agent SDKs (no scaffold rule applies).
    /// </summary>
    /// <param name="runtime">Declared runtime, or <c>null</c>.</param>
    /// <param name="firstRegisteredAt">When the agent was registered.</param>
    /// <param name="now">Evaluation time.</param>
    /// <returns>The result and its reasons.</returns>
    public StackConformance EvaluateAgent(ServerStack? runtime, DateTimeOffset firstRegisteredAt, DateTimeOffset now) =>
        Evaluate(runtime, firstRegisteredAt, now, AgentSdks ?? [], null, scaffoldRequired: false);

    /// <summary>
    /// Evaluates a stack against a list of SDKs and an optional scaffold rule.
    /// </summary>
    private StackConformance Evaluate(ServerStack? stack, DateTimeOffset firstRegisteredAt, DateTimeOffset now, IReadOnlyList<ApprovedSdk> sdks, string? scaffoldMin, bool scaffoldRequired)
    {
        if (stack?.ProtocolVersion is { } protocol && !ProtocolVersions.Contains(protocol, StringComparer.Ordinal))
        {
            return new StackConformance(StackResult.ProtocolRefused, [$"MCP protocol {protocol} is not one the gateways negotiate ({string.Join(", ", ProtocolVersions)})."], null);
        }

        var reasons = Problems(stack, DateOnly.FromDateTime(now.UtcDateTime), sdks, scaffoldMin, scaffoldRequired).ToList();
        if (reasons.Count == 0) return new StackConformance(StackResult.Conforming, [], null);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var legacy = DateOnly.FromDateTime(firstRegisteredAt.UtcDateTime) < EffectiveFrom && (LegacySunset is not { } sunset || today <= sunset);
        return new StackConformance(legacy ? StackResult.Legacy : StackResult.NonConforming, reasons, legacy ? LegacySunset : null);
    }

    /// <summary>
    /// Returns why a stack does not conform.
    /// </summary>
    private static IEnumerable<string> Problems(ServerStack? stack, DateOnly today, IReadOnlyList<ApprovedSdk> sdks, string? scaffoldMin, bool scaffoldRequired)
    {
        if (scaffoldRequired && stack?.ScaffoldVersion is null) yield return "No scaffold version is declared; servers are built from the approved scaffold (MS-06).";
        if (stack?.ProtocolVersion is null) yield return "No MCP protocol version is declared.";
        if (stack?.SdkName is not { } name || stack.SdkVersion is not { } version)
        {
            yield return "No SDK name and version are declared.";
        }
        else if (sdks.FirstOrDefault(s => s.Name == name) is not { } approved)
        {
            yield return $"SDK '{name}' is not approved.";
        }
        else
        {
            if (!SemanticVersion.TryParse(version, out var actual) || actual.CompareTo(SemanticVersion.Parse(approved.MinVersion)) < 0)
            {
                yield return $"SDK '{name}' {version} is below the approved minimum {approved.MinVersion}.";
            }

            if (approved.SupportedUntil is { } until && today > until) yield return $"SDK '{name}' left its support window on {until:yyyy-MM-dd}.";
        }

        if (scaffoldMin is { } minimum && stack?.ScaffoldVersion is { } scaffold
            && (!SemanticVersion.TryParse(scaffold, out var scaffoldVersion) || scaffoldVersion.CompareTo(SemanticVersion.Parse(minimum)) < 0))
        {
            yield return $"Scaffold {scaffold} is below the approved minimum {minimum}.";
        }
    }
}

/// <summary>
/// Outcome of evaluating a server's stack.
/// </summary>
public enum StackResult
{
    /// <summary>No approved-stack policy is configured.</summary>
    Unevaluated,

    /// <summary>Meets the policy.</summary>
    Conforming,

    /// <summary>Registered before the policy took effect; admitted and flagged until the sunset.</summary>
    Legacy,

    /// <summary>Does not meet the policy; refused while approved-server-stack is enforced.</summary>
    NonConforming,

    /// <summary>Speaks a protocol the gateways cannot negotiate; always refused.</summary>
    ProtocolRefused,
}

/// <summary>
/// A server's conformance.
/// </summary>
/// <param name="Result">Result.</param>
/// <param name="Reasons">Why it does not conform.</param>
/// <param name="SunsetOn">Last day a legacy server is admitted.</param>
public sealed record StackConformance(StackResult Result, IReadOnlyList<string> Reasons, DateOnly? SunsetOn)
{
    /// <summary>The result when no policy is configured.</summary>
    public static StackConformance Unevaluated { get; } = new(StackResult.Unevaluated, [], null);

    /// <summary>Whether the server may be routed regardless of approved-server-stack (conforming, legacy or unevaluated).</summary>
    public bool Admitted => Result is StackResult.Conforming or StackResult.Legacy or StackResult.Unevaluated;
}
