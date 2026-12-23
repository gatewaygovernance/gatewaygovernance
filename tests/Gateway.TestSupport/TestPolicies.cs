using Platform.Policy;

namespace Gateway.TestSupport;

/// <summary>
/// Builders for effective policies as the registry would return them.
/// </summary>
public static class TestPolicies
{
    /// <summary>Catalog key of the test backend.</summary>
    public const string ServerKey = "claims-mcp";

    /// <summary>Backend endpoint (routed to the in-process test server).</summary>
    public const string Endpoint = "https://claims-mcp.test/mcp";

    /// <summary>Persona granted the claims tool.</summary>
    public const string Persona = "pharmacy_user";

    /// <summary>
    /// An active agent granted <c>claims_lookup</c> for <see cref="Persona"/> on a passthrough server.
    /// </summary>
    /// <param name="principal">Agent principal.</param>
    /// <param name="lifecycle">Lifecycle state.</param>
    /// <param name="environment">Registered environment.</param>
    /// <param name="forwarding">Server forwarding strategy.</param>
    /// <param name="toolCallsPerMinute">Per-tool ceiling on the grant.</param>
    /// <param name="agentId">Agent id (random when omitted).</param>
    /// <param name="compliance">Compliance settings (the healthcare profile set when omitted).</param>
    /// <returns>The policy.</returns>
    public static EffectivePolicyDto ClaimsAgent(
        string principal,
        string lifecycle = "active",
        string environment = "prod",
        string forwarding = "passthrough-mtls",
        int toolCallsPerMinute = 30,
        Guid? agentId = null,
        ComplianceSettingsDto? compliance = null) => new(
        agentId ?? Guid.NewGuid(),
        $"agent-{principal}",
        "Claims Agent",
        lifecycle,
        environment,
        principal,
        Guid.NewGuid(),
        Guid.NewGuid(),
        1,
        120,
        [new PolicyGrantDto(Persona, ServerKey, "claims_lookup", ["claims"], toolCallsPerMinute)],
        [Server(forwarding)],
        compliance ?? TestCompliance.Health);

    /// <summary>
    /// The test backend's catalog entry with every <see cref="TestCatalog"/> tool (only <c>claims_lookup</c> is granted by
    /// default).
    /// </summary>
    /// <param name="forwarding">Forwarding strategy.</param>
    /// <param name="key">Catalog key.</param>
    /// <param name="endpoint">Endpoint.</param>
    /// <returns>The server.</returns>
    public static CatalogServerDto Server(string forwarding = "passthrough-mtls", string key = ServerKey, string endpoint = Endpoint) => new(
        key,
        "Claims MCP",
        endpoint,
        "1.0.0",
        "api://claims-mcp",
        forwarding,
        true,
        TestCatalog.All,
        TestCatalog.Prompts,
        TestCatalog.Resources);

    /// <summary>
    /// A grant of a prompt or resource for <see cref="Persona"/> on the test server, acknowledging its data classes.
    /// </summary>
    /// <param name="capability">Catalog prompt or resource.</param>
    /// <param name="callsPerMinute">Per-capability ceiling.</param>
    /// <returns>The grant.</returns>
    public static PolicyGrantDto Grant(ICatalogCapabilityDto capability, int? callsPerMinute = null) =>
        new(Persona, ServerKey, capability.Name, capability.DataClasses, callsPerMinute,
            Kind: capability is CatalogPromptDto ? CapabilityKinds.Prompt : capability is CatalogResourceDto ? CapabilityKinds.Resource : CapabilityKinds.Tool);
}
