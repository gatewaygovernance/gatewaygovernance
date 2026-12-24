using Registry.Domain.Agents;
using Registry.Domain.Catalog;
using Registry.Domain.Contracts;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Agents;

/// <summary>
/// class-limits: enterprise agents may not exceed tier 2, handle regulated data, use non-catalog connectors, serve external
/// personas or call writing tools; application agents are unaffected.
/// </summary>
public sealed class ClassCrossingTests
{
    private readonly CatalogFixture _fixture = new();

    /// <summary>Registration limits apply to enterprise agents only.</summary>
    [Fact]
    public void Registration_IsBoundedForEnterprise()
    {
        var catalog = new HashSet<string>(StringComparer.Ordinal) { "claims-mcp" };

        var violations = ClassCrossingRules.ForRegistration(AgentClass.Enterprise, 3, ["phi"], ["claims-mcp", "shadow-mcp"], catalog, _fixture.Compliance);

        Assert.Equal(["class.enterprise_tier", "class.enterprise_regulated_data", "class.enterprise_non_catalog_connector"], violations.Select(v => v.Code));
        Assert.Empty(ClassCrossingRules.ForRegistration(AgentClass.Application, 4, ["phi"], ["shadow-mcp"], catalog, _fixture.Compliance));
        Assert.Empty(ClassCrossingRules.ForRegistration(AgentClass.Enterprise, 2, [], ["claims-mcp"], catalog, _fixture.Compliance));
    }

    /// <summary>Grants of regulated data, to external personas or of writing tools are refused for enterprise agents.</summary>
    [Fact]
    public void Grants_AreBoundedForEnterprise()
    {
        var server = McpServer.Register(
            CatalogFixture.ServerKey,
            _fixture.Definition() with
            {
                Tools = [CatalogFixture.Tool(CatalogFixture.PlainTool, ["formulary"]), CatalogFixture.Tool("formulary_update", ["formulary"]) with { Writes = true, Idempotent = true }],
            },
            _fixture.Compliance,
            _fixture.Policy,
            _fixture.Now);
        var references = _fixture.References(server);
        ContractGrant[] plain = [new("pharmacy_user", CatalogFixture.ServerKey, CatalogFixture.PlainTool, ["formulary"], null)];
        ContractGrant[] wide =
        [
            new("pharmacy_user", CatalogFixture.ServerKey, CatalogFixture.PlainTool, ["claims"], null),
            new("pharmacy_user", CatalogFixture.ServerKey, "formulary_update", ["formulary"], null),
        ];

        Assert.Empty(ClassCrossingRules.ForGrants(AgentClass.Enterprise, plain, references, _fixture.Compliance));
        Assert.Equal(["class.enterprise_regulated_data", "class.enterprise_write_tool"], ClassCrossingRules.ForGrants(AgentClass.Enterprise, wide, references, _fixture.Compliance).Select(v => v.Code));
        Assert.Empty(ClassCrossingRules.ForGrants(AgentClass.Application, wide, references, _fixture.Compliance));
    }
}
