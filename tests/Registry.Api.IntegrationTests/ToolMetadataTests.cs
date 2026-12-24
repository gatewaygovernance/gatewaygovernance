using System.Net;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Catalog;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0013 slice 1 through the API: tool-metadata refuses tools without metadata, the catalog returns it to gateways, and a
/// grant without a rate takes the tool's default.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ToolMetadataTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>A tool without writes or scope is refused while tool-metadata is enforced.</summary>
    [Fact]
    public async Task UndeclaredTool_IsRefused()
    {
        var owner = await Scenario.PersonAsync("owner-ms03@example.test");
        var request = ScenarioBuilder.ServerRequest(owner.Id);
        var bare = request with { Tools = [request.Tools[0] with { Writes = null, RequiredScope = null }] };

        var response = await As(TestUsers.Pipeline).SendAsync(HttpMethod.Put, "/v1/catalog/servers/claims-ms03", bare);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("catalog.tool_writes_undeclared", body, StringComparison.Ordinal);
        Assert.Contains("catalog.tool_scope_missing", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// The tool's metadata reaches the gateway, and its default rate fills a grant without one. The agent is tier 3, so
    /// a first contract granting a writing tool stays within its declared scope.
    /// </summary>
    [Fact]
    public async Task Metadata_ReachesGatewayPolicy()
    {
        var agent = await Scenario.ActiveAgentAsync("ms03", "spn-ms03", riskTier: 3);
        var request = ScenarioBuilder.ServerRequest(agent.SponsorId);
        var tool = request.Tools[0] with { Writes = true, Idempotent = true, DataClassesWritten = ["claims"], DefaultCallsPerMinute = 12 };
        await As(TestUsers.Pipeline).SendOkAsync<McpServerResponse>(HttpMethod.Put, "/v1/catalog/servers/claims-rate", request with { Tools = [tool] });
        await As(TestUsers.Approver).SendOkAsync<McpServerResponse>(HttpMethod.Post, "/v1/catalog/servers/claims-rate/activate");
        var draft = await As(TestUsers.Pipeline).SendOkAsync<Contracts.AccessContracts.AccessContractResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/contracts", ScenarioBuilder.Terms("claims-rate") with
            {
                Grants = [.. ScenarioBuilder.Terms("claims-rate").Grants.Select(g => g with { CallsPerMinute = null })],
            });
        await As(TestUsers.Pipeline).SendOkAsync<Contracts.AccessContracts.AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
        await As(TestUsers.ComplianceReviewer).SendOkAsync<Contracts.AccessContracts.AccessContractResponse>(
            HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new Contracts.AccessContracts.ReviewRequest(true, null));
        await As(TestUsers.Approver).SendOkAsync<Contracts.AccessContracts.AccessContractResponse>(
            HttpMethod.Post, $"/v1/contracts/{draft.Id}/approval", new Contracts.AccessContracts.ApprovalDecisionRequest(true, "ok"));

        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-ms03");

        Assert.Equal(12, Assert.Single(policy.Grants).CallsPerMinute);
        var catalogTool = Assert.Single(Assert.Single(policy.Servers).Tools);
        Assert.Equal((true, true), (catalogTool.Writes, catalogTool.Idempotent));
    }
}
