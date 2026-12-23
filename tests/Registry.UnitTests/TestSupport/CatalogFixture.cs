using Registry.Domain.Personas;
using Registry.Domain.Catalog;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;

namespace Registry.UnitTests.TestSupport;

/// <summary>
/// Builds HIPAA-profile catalog servers and contract terms for catalog and contract tests.
/// </summary>
public sealed class CatalogFixture
{
    /// <summary>Catalog key of the fixture server.</summary>
    public const string ServerKey = "claims-mcp";

    /// <summary>Tool touching PHI (claims).</summary>
    public const string PhiTool = "claims_lookup";

    /// <summary>Tool touching only non-regulated data (formulary).</summary>
    public const string PlainTool = "formulary_search";

    /// <summary>Fixed evaluation time.</summary>
    public DateTimeOffset Now { get; } = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>HIPAA rules.</summary>
    public ComplianceContext Compliance { get; } = Profiles.Compose("hipaa");

    /// <summary>Default (secure) catalog policy.</summary>
    public CatalogPolicy Policy { get; } = new();

    /// <summary>
    /// A server definition with one PHI tool and one formulary tool.
    /// </summary>
    /// <param name="forwarding">Forwarding strategy.</param>
    /// <param name="endpoint">Endpoint URL.</param>
    /// <returns>The definition.</returns>
    public McpServerDefinition Definition(
        CredentialForwarding forwarding = CredentialForwarding.TokenExchange,
        string endpoint = "https://claims-mcp.internal/mcp") => new(
        "Claims MCP",
        endpoint,
        "1.2.0",
        Guid.NewGuid(),
        "api://claims-mcp",
        forwarding,
        [
            Tool(PhiTool, ["claims"]),
            Tool(PlainTool, ["formulary"]),
        ],
        "abc123",
        Now.AddMinutes(-30));

    /// <summary>
    /// Registers the fixture server.
    /// </summary>
    /// <param name="forwarding">Forwarding strategy.</param>
    /// <returns>The server in Draft.</returns>
    public McpServer Server(CredentialForwarding forwarding = CredentialForwarding.TokenExchange) =>
        McpServer.Register(ServerKey, Definition(forwarding), Compliance, Policy, Now);

    /// <summary>
    /// A tool declaration with a simple object schema.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="dataClasses">Data classes.</param>
    /// <param name="inputSchema">Input schema JSON.</param>
    /// <returns>The declaration.</returns>
    public static ToolDefinition Tool(string name, string[] dataClasses, string inputSchema = """{"type":"object","properties":{"id":{"type":"string"}}}""") =>
        new(name, $"Looks up {name} records.", inputSchema, null, dataClasses, $"{name}.read", ToolAttestationStatus.Attested, Writes: false);

    /// <summary>
    /// Contract terms granting the PHI tool to the pharmacy_user persona.
    /// </summary>
    /// <param name="dataClasses">Acknowledged data classes.</param>
    /// <param name="persona">Persona.</param>
    /// <returns>The terms.</returns>
    public ContractTerms Terms(string[]? dataClasses = null, string persona = "pharmacy_user") => new(
        [new ContractGrant(persona, ServerKey, PhiTool, dataClasses ?? ["claims"], 30)],
        Now,
        null,
        120);

    /// <summary>
    /// The server and the profile's personas, for contract validation.
    /// </summary>
    /// <param name="server">Server to include.</param>
    /// <returns>The references.</returns>
    public GrantReferences References(McpServer server) => new(new Dictionary<string, McpServer> { [server.Key] = server }, Personas(Compliance, Now));

    /// <summary>
    /// Persona records for every persona the active profiles list, as the registry seeds them.
    /// </summary>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="now">Seeding time.</param>
    /// <returns>Personas by id.</returns>
    public static IReadOnlyDictionary<string, Persona> Personas(ComplianceContext compliance, DateTimeOffset now) =>
        compliance.Personas.ToDictionary(
            id => id,
            id => Persona.FromProfile(id, compliance.Categories.Values.Where(c => c.Regulated).Select(c => c.Id), now),
            StringComparer.Ordinal);
}
