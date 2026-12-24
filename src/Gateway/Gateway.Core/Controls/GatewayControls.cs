using Platform.Controls.Catalog;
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

    /// <summary>token-scopes: tokens must carry the scopes their identity provider is required to grant.</summary>
    public const string TokenScopes = IdentityControls.TokenScopes;

    /// <summary>persona-assurance: the subject meets its persona's identity provider and assurance levels.</summary>
    public const string PersonaAssurance = IdentityControls.PersonaAssurance;

    /// <summary>write-approval: at tiers that require it, every call to a writing tool needs the person's approval token.</summary>
    public const string WriteApproval = ControlKeys.WriteApproval;

    /// <summary>session-limit: sessions and the person's authentication last no longer than the agent's tier allows.</summary>
    public const string SessionLimit = IdentityControls.SessionLimit;

    /// <summary>token-claim-screening: no sensitive data in token claims.</summary>
    public const string TokenClaimScreening = ControlKeys.TokenClaimScreening;

    /// <summary>nonprod-data: identities outside production see no capability touching regulated data.</summary>
    public const string NonProductionRegulatedData = ControlKeys.NonProductionData;

    /// <summary>admin-mfa: administrators must prove MFA on the admin plane.</summary>
    public const string AdminMfa = ControlKeys.AdminMfa;

    /// <summary>contract-authorization: a capability the contract does not grant is refused (default deny; never off).</summary>
    public const string ContractAuthorization = ControlKeys.ContractAuthorization;

    /// <summary>rate-limits: agent and capability rate ceilings.</summary>
    public const string RateLimits = ControlKeys.RateLimits;

    /// <summary>backend-mtls: the gateway authenticates to MCP servers with its mTLS client certificate (ADR-0002).</summary>
    public const string BackendMutualTls = ControlKeys.BackendMutualTls;

    /// <summary>result-inspection: tool, prompt and resource results are inspected (sensitive data, prompt injection, guardrail).</summary>
    public const string ResultInspection = ControlKeys.ResultInspection;

    /// <summary>
    /// manifest-pinning: what a server advertises matches the pinned manifest (rug-pull defence).
    /// </summary>
    public const string ManifestPinning = ControlKeys.ManifestPinning;

    /// <summary>The deprecated platform switch that let contracts' shadow periods relax contract-authorization and rate-limits.</summary>
    public const string LegacyShadowSwitch = "Gateway:AllowShadowMode";
}
