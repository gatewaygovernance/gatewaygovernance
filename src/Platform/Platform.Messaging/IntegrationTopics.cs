namespace Platform.Messaging;

/// <summary>
/// Topic names shared by publishers and subscribers. One topic per kind of change, so each gateway subscribes
/// only to what it enforces.
/// </summary>
public static class IntegrationTopics
{
    /// <summary>An access contract was created, reviewed, approved, rejected or revoked.</summary>
    public const string ContractChanged = "contract-changed";

    /// <summary>An MCP server or its tool catalog changed.</summary>
    public const string CatalogChanged = "catalog-changed";

    /// <summary>An agent changed lifecycle state (e.g. suspended or retired).</summary>
    public const string AgentStateChanged = "agent-state-changed";

    /// <summary>A gateway enforcement level (throttle / suspend / deny / deny-all) changed.</summary>
    public const string EnforcementChanged = "enforcement-changed";

    /// <summary>Alerts for agent sponsors (rate-ceiling breaches, break-glass use).</summary>
    public const string SponsorAlerts = "sponsor-alerts";

    /// <summary>A gateway saw a server advertise a tool whose manifest differs from its pinned hash (rug-pull, C7).</summary>
    public const string ToolManifestMismatch = "tool-manifest-mismatch";

    /// <summary>Reconciliation found drift between the registry, the directory and the gateways (RG-I03).</summary>
    public const string ReconciliationDrift = "reconciliation-drift";

    /// <summary>Agent lifecycle events for the SIEM and sponsors (identity created, sponsor changed, scope changed, suspended, ...).</summary>
    public const string AgentLifecycle = "agent-lifecycle";
}
