using System.Net;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;
using Registry.Contracts.Audit;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// End-to-end lifecycle under the HIPAA profile: register, assess, approve (with SoD), attest, activate.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AgentLifecycleTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>A tier-3 PHI agent moves Draft to Active only once every profile-required piece of evidence exists.</summary>
    [Fact]
    public async Task Agent_ProgressesFromDraftToActive_WhenEvidenceIsComplete()
    {
        var editor = As(TestUsers.Editor);
        var agent = await RegisterPhiAgentAsync(editor, withBaa: true);
        var approver = As(TestUsers.Approver);

        await AssertBlockedAsync(approver, agent.Id, LifecycleState.Approved, "risk.assessment_missing");

        var assessment = await editor.SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(3, "PHI claims lookup", "RA-1"));
        await ApproveAsync(TestUsers.Approver, agent.Id, assessment.Id, "Registry.Approver");
        await ApproveAsync(TestUsers.PrivacyApprover, agent.Id, assessment.Id, "PrivacyOfficer");

        Assert.Equal(HttpStatusCode.OK, (await approver.TransitionAsync(agent.Id, LifecycleState.Approved)).StatusCode);
        await AssertBlockedAsync(approver, agent.Id, LifecycleState.Active, "attestation.missing_or_expired");

        await approver.SendOkAsync<AttestationResponse>(
            HttpMethod.Post,
            $"/v1/agents/{agent.Id}/attestations",
            new AttestationRequest("workload-identity-federation", RegistryApiDriver.ProdPrincipal, "ATT-1", DateTimeOffset.UtcNow.AddDays(90)));

        var activated = await (await approver.TransitionAsync(agent.Id, LifecycleState.Active)).ReadAsync<AgentResponse>();
        Assert.Equal(LifecycleState.Active, activated.LifecycleState);
        Assert.True(activated.HandlesRegulatedData);

        Assert.Equal(2L, await ScalarAsync<long>("""SELECT count(*) FROM outbox_messages WHERE "Type" = 'AgentStateChanged'"""));
        var history = await As(TestUsers.Admin).SendOkAsync<List<AuditEventDto>>(HttpMethod.Get, $"/v1/audit?entityType=Agent&entityId={agent.Id}");
        Assert.Equal(3, history.Count);
        Assert.All(history.Where(e => e.Action == "updated"), e => Assert.Equal(TestUsers.Approver.Subject, e.ActorId));
    }

    /// <summary>Without the vendor BAA required for PHI, approval is blocked even with full approvals.</summary>
    [Fact]
    public async Task Approval_WithoutBaa_IsBlocked()
    {
        var editor = As(TestUsers.Editor);
        var agent = await RegisterPhiAgentAsync(editor, withBaa: false);
        var assessment = await editor.SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(3, "summary", null));
        await ApproveAsync(TestUsers.Approver, agent.Id, assessment.Id, "Registry.Approver");
        await ApproveAsync(TestUsers.PrivacyApprover, agent.Id, assessment.Id, "PrivacyOfficer");

        await AssertBlockedAsync(As(TestUsers.Approver), agent.Id, LifecycleState.Approved, "vendor.agreement_missing");
    }

    /// <summary>A person holding both Editor and Approver cannot approve an assessment they authored.</summary>
    [Fact]
    public async Task Assessor_CannotApproveOwnAssessment()
    {
        var dualRole = new TestUser("dual-role", "Registry.Editor", "Registry.Approver");
        var driver = As(dualRole);
        var agent = await RegisterPhiAgentAsync(As(TestUsers.Editor), withBaa: true);
        var assessment = await driver.SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(3, "summary", null));

        var response = await driver.SendAsync(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/approvals", new RiskApprovalRequest("Registry.Approver", null));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("sod.self_approval", await response.ViolationCodesAsync());
    }

    /// <summary>Approving in a role the caller does not hold is forbidden.</summary>
    [Fact]
    public async Task Approval_InRoleNotHeld_IsForbidden()
    {
        var agent = await RegisterPhiAgentAsync(As(TestUsers.Editor), withBaa: true);
        var assessment = await As(TestUsers.Editor).SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(3, "summary", null));

        var response = await As(TestUsers.Approver).SendAsync(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/approvals", new RiskApprovalRequest("PrivacyOfficer", null));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Creates a sponsor, theme and vendor (optionally with a BAA) and registers a tier-3 PHI agent.
    /// </summary>
    private static async Task<AgentResponse> RegisterPhiAgentAsync(RegistryApiDriver editor, bool withBaa)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var sponsor = await editor.CreatePersonAsync($"sponsor-{suffix}@example.test");
        var theme = await editor.CreateThemeAsync($"Claims {suffix}");
        var vendor = await editor.CreateVendorAsync($"Vendor {suffix}", withBaa ? "baa" : null);
        return await editor.RegisterAgentAsync(RegistryApiDriver.AgentRequestFor($"agent-{suffix}", sponsor.Id, theme.Id, vendor.Id, "phi"));
    }

    /// <summary>
    /// Approves an assessment as the given user in the given role.
    /// </summary>
    private Task<RiskAssessmentResponse> ApproveAsync(TestUser user, Guid agentId, Guid assessmentId, string role) =>
        As(user).SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agentId}/risk-assessments/{assessmentId}/approvals", new RiskApprovalRequest(role, null));

    /// <summary>
    /// Asserts a transition is rejected with the given violation code.
    /// </summary>
    private static async Task AssertBlockedAsync(RegistryApiDriver driver, Guid agentId, LifecycleState target, string expectedCode)
    {
        var response = await driver.TransitionAsync(agentId, target);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(expectedCode, await response.ViolationCodesAsync());
    }
}
