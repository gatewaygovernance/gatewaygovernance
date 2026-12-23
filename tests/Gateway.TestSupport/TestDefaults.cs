namespace Gateway.TestSupport;

/// <summary>
/// Constants shared by gateway test doubles.
/// </summary>
public static class TestDefaults
{
    /// <summary>Audience every test token targets.</summary>
    public const string Audience = "mcp-gateway";

    /// <summary>Issuer trusted for agent (actor) tokens.</summary>
    public const string AgentIssuer = "https://agents.test";

    /// <summary>Issuer trusted for human (subject) tokens.</summary>
    public const string HumanIssuer = "https://humans.test";

    /// <summary>Scope the gateway requires on agent tokens from <see cref="AgentIssuer"/> (token-scopes).</summary>
    public const string AgentScope = "Mcp.Invoke";

    /// <summary>Claims every agent token carries by default: the required scope as an application role.</summary>
    public static IReadOnlyDictionary<string, object> AgentClaims { get; } = new Dictionary<string, object> { ["roles"] = new[] { AgentScope } };
}
