using System.Net;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0012 slice 2 through the API: a contract version that adds a persona cannot be approved until a five-axis
/// assessment covering it is proposed, confirmed by a security reviewer and approved for its tier (GV-G11, GV-G12).
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class RetieringTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>The widened version is refused, then approved once a covering assessment is in place.</summary>
    [Fact]
    public async Task WideningContract_NeedsFiveAxisAssessment()
    {
        var agent = await Scenario.ActiveAgentAsync("retier", "spn-retier");
        var server = await Scenario.ActiveServerAsync("claims-retier", agent.SponsorId);
        await Scenario.ApprovedContractAsync(agent.Id, server.Key);
        var widened = ScenarioBuilder.Terms(server.Key) with
        {
            Grants = [.. ScenarioBuilder.Terms(server.Key).Grants, new ContractGrantDto("member", server.Key, ScenarioBuilder.PhiTool, ["claims"], 30)],
        };
        var v2 = await ReviewedAsync(agent.Id, widened);

        var refused = await As(TestUsers.Approver).SendAsync(HttpMethod.Post, $"/v1/contracts/{v2.Id}/approval", new ApprovalDecisionRequest(true, "ok"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("risk.retier_required", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var assessment = await As(TestUsers.Editor).SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/five-axis",
            new FiveAxisAssessmentRequest(new RiskDeclarationDto("read", "person", "internal"), null, null, "Adds members to the claims lookup.", null));
        Assert.Equal((4, 4), (assessment.Tier, assessment.Axes!.Data));
        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Editor).SendAsync(HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/security-confirmation")).StatusCode);
        await As(TestUsers.SecurityReviewer).SendOkAsync<RiskAssessmentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/security-confirmation");
        foreach (var (user, role) in new[] { (TestUsers.Approver, "Registry.Approver"), (TestUsers.PrivacyApprover, "PrivacyOfficer"), (TestUsers.SecurityApprover, "SecurityOfficer") })
        {
            await As(user).SendOkAsync<RiskAssessmentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/approvals", new RiskApprovalRequest(role, null));
        }

        var approved = await As(TestUsers.Approver).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{v2.Id}/approval", new ApprovalDecisionRequest(true, "ok"));
        Assert.Equal(ContractStatus.Approved, approved.Status);

        // The approved tier-4 assessment raises the agent's tier, and the HIPAA tier-4 floors and requirements reach the gateway.
        var policy = await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-retier");
        Assert.Equal(4, policy.RiskTier);
        Assert.Equal("enforce", policy.ControlFloors!["contract-authorization"]);
        Assert.Equal("enforce", policy.ControlFloors["nonprod-data"]);

        // Gateways older than ADR-0029 know the controls by their former ids only.
        Assert.All(["MG-02", "LG-06", "MG-05", "PL-03", "ID-01"], id => Assert.Equal("enforce", policy.ControlFloors[id]));
        Assert.Equal(new PolicyTierRequirementsDto(true, 30), policy.TierRequirements);

        // A newer, unapproved, lower assessment does not lower the tier (audit 2026-11, finding 8).
        await As(TestUsers.Editor).SendOkAsync<RiskAssessmentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(1, "lower", null));
        Assert.Equal(4, (await As(TestUsers.Gateway).SendOkAsync<EffectivePolicyDto>(HttpMethod.Get, "/v1/gateway/policies/spn-retier")).RiskTier);
    }

    /// <summary>
    /// Drafts, submits and reviews a contract version.
    /// </summary>
    private async Task<AccessContractResponse> ReviewedAsync(Guid agentId, ContractTermsRequest terms)
    {
        var draft = await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/agents/{agentId}/contracts", terms);
        await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
        return await As(TestUsers.ComplianceReviewer).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new ReviewRequest(true, null));
    }
}
