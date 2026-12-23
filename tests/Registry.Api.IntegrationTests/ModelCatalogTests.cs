using System.Net;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Models;
using Registry.Contracts.Vendors;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0016 slice 2 through the API: a model may receive regulated data only from a vendor holding the required
/// agreement; the allowlist gives an agent the approved models it declares that cover its grants; contract budgets
/// reach the gateway policy.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ModelCatalogTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>Agreements gate regulated classes; the allowlist and budgets follow the contract.</summary>
    [Fact]
    public async Task Allowlist_AndBudgets_FollowTheContract()
    {
        var agent = await Scenario.ActiveAgentAsync("models", "spn-models");
        var server = await Scenario.ActiveServerAsync("claims-models", agent.SponsorId);
        var vendor = (await As(TestUsers.Reader).SendOkAsync<List<VendorResponse>>(HttpMethod.Get, "/v1/vendors")).Single(v => v.Name == "Vendor models");
        var bare = await As(TestUsers.Editor).CreateVendorAsync("Vendor without BAA");

        var refused = await As(TestUsers.Pipeline).SendAsync(HttpMethod.Put, "/v1/models/no-baa", Model(bare.Id, "model-x", ["claims"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("model.agreement_missing", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await As(TestUsers.Pipeline).SendOkAsync<ModelResponse>(HttpMethod.Put, "/v1/models/model-x-phi", Model(vendor.Id, "model-x", ["claims"]));
        await As(TestUsers.Pipeline).SendOkAsync<ModelResponse>(HttpMethod.Put, "/v1/models/model-x-plain", Model(vendor.Id, "model-x", ["formulary"]));
        await As(TestUsers.Pipeline).SendOkAsync<ModelResponse>(HttpMethod.Put, "/v1/models/undeclared", Model(vendor.Id, "other-model", ["claims"]));

        var terms = ScenarioBuilder.Terms(server.Key) with { Budgets = [new ContractBudgetDto(null, 200_000, 150m, "usd")] };
        var draft = await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/contracts", terms);
        await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
        await As(TestUsers.ComplianceReviewer).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new ReviewRequest(true, null));
        await As(TestUsers.Approver).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/approval", new ApprovalDecisionRequest(true, "ok"));

        var allowlist = await As(TestUsers.Gateway).SendOkAsync<ModelAllowlist>(HttpMethod.Get, "/v1/gateway/models/allowlist/spn-models");
        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-models");

        Assert.Equal(["model-x-phi"], allowlist.Models.Select(m => m.Key));
        Assert.Equal(new PolicyBudgetDto(null, 200_000, 150m, "USD"), Assert.Single(policy.Budgets!));
    }

    /// <summary>
    /// Builds a model request.
    /// </summary>
    private static ModelRequest Model(Guid vendorId, string modelId, IReadOnlyList<string> dataClasses) =>
        new(vendorId, modelId, ["2026-09-01"], dataClasses, 0, true, null, "approved");
}
