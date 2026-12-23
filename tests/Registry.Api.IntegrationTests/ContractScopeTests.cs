using System.Net;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Catalog;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Security audit 2026-11, finding 3 through the API: contract grants are held to the agent's declared scope. A grant
/// over a regulated category the agent does not declare is refused when drafting, and a first version that reaches a
/// tool action above the agent's tier needs a covering assessment like any widening version.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ContractScopeTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>An agent declaring no categories cannot be granted PHI.</summary>
    [Fact]
    public async Task GrantOverUndeclaredCategory_IsRefused()
    {
        var owner = await Scenario.PersonAsync("owner-scope@example.test");
        var server = await Scenario.ActiveServerAsync("claims-scope", owner.Id);
        var editor = As(TestUsers.Editor);
        var theme = await editor.CreateThemeAsync("Theme scope");
        var vendor = await editor.CreateVendorAsync("Vendor scope");
        var agent = await editor.RegisterAgentAsync(RegistryApiDriver.AgentRequestFor("agent-scope", owner.Id, theme.Id, vendor.Id, null, 1, "spn-scope"));

        var refused = await As(TestUsers.Pipeline).SendAsync(HttpMethod.Post, $"/v1/agents/{agent.Id}/contracts", ScenarioBuilder.Terms(server.Key));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("contract.category_not_declared", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>A first version granting a writing tool to a tier-1 agent is not approved without a re-tier.</summary>
    [Fact]
    public async Task FirstContractBeyondDeclaredTier_NeedsRetier()
    {
        var agent = await Scenario.ActiveAgentAsync("first", "spn-first");
        var request = ScenarioBuilder.ServerRequest(agent.SponsorId);
        var writer = request.Tools[0] with { Writes = true, Idempotent = true, DataClassesWritten = ["claims"] };
        await As(TestUsers.Pipeline).SendOkAsync<McpServerResponse>(HttpMethod.Put, "/v1/catalog/servers/claims-first", request with { Tools = [writer] });
        await As(TestUsers.Approver).SendOkAsync<McpServerResponse>(HttpMethod.Post, "/v1/catalog/servers/claims-first/activate");
        var draft = await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/contracts", ScenarioBuilder.Terms("claims-first"));
        await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
        await As(TestUsers.ComplianceReviewer).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new ReviewRequest(true, null));

        var refused = await As(TestUsers.Approver).SendAsync(HttpMethod.Post, $"/v1/contracts/{draft.Id}/approval", new ApprovalDecisionRequest(true, "ok"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("risk.retier_required", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
