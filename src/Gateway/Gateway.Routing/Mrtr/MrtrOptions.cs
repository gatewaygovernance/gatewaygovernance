namespace Gateway.Routing.Mrtr;

/// <summary>
/// Multi round-trip request settings (MCP 2026-07-28, SEP-2322), bound from <c>Gateway:Mrtr</c>. Defaults are the
/// secure production values: only form-mode elicitation is relayed to agents. Sampling lets a server drive the agent's
/// model and roots disclose the agent's environment; both are deprecated by the specification and refused unless
/// explicitly allowed. URL-mode elicitation sends users to a server-chosen URL and is refused unless allowed.
/// </summary>
public sealed class MrtrOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Gateway:Mrtr";

    /// <summary>Input request methods a backend may ask an agent for.</summary>
    public List<string> AllowedInputRequests { get; set; } = ["elicitation/create"];

    /// <summary>Elicitation modes relayed (<c>form</c>, <c>url</c>).</summary>
    public List<string> AllowedElicitationModes { get; set; } = ["form"];

    /// <summary>Most input requests in one interim result.</summary>
    public int MaxInputRequests { get; set; } = 8;

    /// <summary>How long an agent may take to answer before the sealed request state expires.</summary>
    public TimeSpan StateLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Base64 256-bit key sealing request state, shared by every replica (from Key Vault, key-per-file). Without it each
    /// replica uses a random key, so a retry reaching another replica is refused (fail closed).
    /// </summary>
    public string? StateKey { get; set; }
}
