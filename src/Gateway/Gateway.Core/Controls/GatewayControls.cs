using Platform.Identity;

namespace Gateway.Core.Controls;

/// <summary>
/// The MCP gateway's control ids and component name (ADR-0011). Each control is registered next to the code that
/// enforces it; its mode is read from the gateway's controls file, <c>controls/mcp-gateway.yaml</c>.
/// </summary>
public static class GatewayControls
{
    /// <summary>Component name; the controls file is <c>{Component}.yaml</c>.</summary>
    public const string Component = "mcp-gateway";

    /// <summary>EB-02: tokens must carry the scopes their identity provider is required to grant.</summary>
    public const string TokenScopes = IdentityControls.TokenScopes;

    /// <summary>AS-01: the subject meets its persona's identity provider and assurance levels.</summary>
    public const string PersonaAssurance = IdentityControls.PersonaAssurance;

    /// <summary>PL-09: at tiers that require it, every call to a writing tool needs the person's approval token.</summary>
    public const string WriteApproval = "PL-09";

    /// <summary>PL-10: sessions and the person's authentication last no longer than the agent's tier allows.</summary>
    public const string SessionLimit = IdentityControls.SessionLimit;

    /// <summary>HI-05: no sensitive data in token claims.</summary>
    public const string TokenClaimScreening = "HI-05";

    /// <summary>ID-01: identities outside production see no capability touching regulated data.</summary>
    public const string NonProductionRegulatedData = "ID-01";

    /// <summary>SP-07: administrators must prove MFA on the admin plane.</summary>
    public const string AdminMfa = "SP-07";

    /// <summary>MG-02: a capability the contract does not grant is refused (default deny; never off).</summary>
    public const string ContractAuthorization = "MG-02";

    /// <summary>MG-05: agent and capability rate ceilings.</summary>
    public const string RateLimits = "MG-05";

    /// <summary>MG-01: the gateway authenticates to MCP servers with its mTLS client certificate (ADR-0002).</summary>
    public const string BackendMutualTls = "MG-01";

    /// <summary>MG-06: tool, prompt and resource results are inspected (sensitive data, prompt injection, guardrail).</summary>
    public const string ResultInspection = "MG-06";

    /// <summary>
    /// PL-01: what a server advertises matches the pinned manifest (rug-pull defence). <c>PL-</c> ids are stack-level
    /// controls added after the first requirement set.
    /// </summary>
    public const string ManifestPinning = "PL-01";

    /// <summary>The deprecated platform switch that let contracts' shadow periods relax MG-02 and MG-05.</summary>
    public const string LegacyShadowSwitch = "Gateway:AllowShadowMode";
}
