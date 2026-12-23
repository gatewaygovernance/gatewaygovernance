using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Catalog;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0013 slice 3 through the API: operations fields, egress and bounds are stored, bounds reach the gateway, and
/// an active server without a runbook or on-call contact is reported.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ServerOperationsTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>Registered bounds reach the gateway; missing operations fields are reported for active servers.</summary>
    [Fact]
    public async Task Bounds_ReachGateway_AndGapsAreReported()
    {
        var agent = await Scenario.ActiveAgentAsync("bounds", "spn-bounds");
        var request = ScenarioBuilder.ServerRequest(agent.SponsorId) with
        {
            RunbookUrl = "https://wiki.example.test/claims-mcp",
            Egress = [new EgressRuleDto("Claims-DB.internal", 5432, "10.20.0.0/16")],
            Bounds = new ServerBoundsSpec(10, 65536, 50),
        };
        var registered = await As(TestUsers.Pipeline).SendOkAsync<McpServerResponse>(HttpMethod.Put, "/v1/catalog/servers/claims-bounds", request);
        await As(TestUsers.Approver).SendOkAsync<McpServerResponse>(HttpMethod.Post, "/v1/catalog/servers/claims-bounds/activate");
        await Scenario.ApprovedContractAsync(agent.Id, "claims-bounds");

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-bounds");
        var report = await As(TestUsers.Reader).SendOkAsync<List<StackConformanceDto>>(HttpMethod.Get, "/v1/reports/stack-conformance");

        Assert.Equal(new EgressRuleDto("claims-db.internal", 5432, "10.20.0.0/16"), Assert.Single(registered.Egress!));
        Assert.Equal(new ServerBoundsDto(10, 65536, 50), Assert.Single(policy.Servers).Bounds);
        Assert.Equal(["onCall"], report.Single(r => r.Key == "claims-bounds").MissingOperations);
    }
}
