using System.Net;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Api.Security;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.BreakGlass;
using Registry.Contracts.People;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Security audit 2026-11, findings 6 and 7 through the API: an agent's sponsor cannot approve its contracts,
/// break-glass grants or risk assessments; an approver without a person record is refused; and editors cannot rebind
/// a person's sign-in subject or reactivate a departed person to get around those checks.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class SeparationOfDutiesTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>The sponsor is refused at every approval about their agent, and so is an unidentified approver.</summary>
    [Fact]
    public async Task Sponsor_CannotApproveTheAgentsAccess()
    {
        var sponsor = Assert.Single(await As(TestUsers.Reader).SendOkAsync<List<PersonResponse>>(HttpMethod.Get, "/v1/persons"), p => p.IdentityProviderSubject == TestUsers.Approver.Subject);
        var server = await Scenario.ActiveServerAsync("claims-sod", sponsor.Id);
        var editor = As(TestUsers.Editor);
        var theme = await editor.CreateThemeAsync("Theme sod");
        var vendor = await editor.CreateVendorAsync("Vendor sod", "baa");
        var agent = await editor.RegisterAgentAsync(RegistryApiDriver.AgentRequestFor("agent-sod", sponsor.Id, theme.Id, vendor.Id, "phi", 1, "spn-sod"));
        var contract = await Scenario.DraftContractAsync(agent.Id, server.Key);
        await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{contract.Id}/submit");
        await As(TestUsers.ComplianceReviewer).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{contract.Id}/review", new ReviewRequest(true, null));
        var assessment = await editor.SendOkAsync<RiskAssessmentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(1, "low", null));
        var breakGlass = await editor.SendOkAsync<BreakGlassResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/break-glass",
            new BreakGlassRequest([new ContractGrantDto("pharmacy_user", server.Key, ScenarioBuilder.PhiTool, ["claims"], null)], "INC-1", 60));
        var approvals = new (string Url, object? Body)[]
        {
            ($"/v1/contracts/{contract.Id}/approval", new ApprovalDecisionRequest(true, "ok")),
            ($"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/approvals", new RiskApprovalRequest("Registry.Approver", null)),
            ($"/v1/break-glass/{breakGlass.Id}/approval", null),
        };

        foreach (var (url, body) in approvals)
        {
            Assert.Contains("sod.sponsor_approval", await RefusedAsync(TestUsers.Approver, url, body));
            Assert.Contains("sod.approver_unidentified", await RefusedAsync(new TestUser("approver-unknown", RegistryRoles.Approver), url, body));
        }
    }

    /// <summary>Editors cannot rebind a subject or reactivate a departed person; identity administrators can.</summary>
    [Fact]
    public async Task Editor_CannotRebindOrReactivatePeople()
    {
        var editor = As(TestUsers.Editor);
        var person = await editor.CreatePersonAsync("dana@example.test");
        var rebind = new PersonRequest(person.DisplayName, person.Email, "idp", TestUsers.Approver.Subject);

        Assert.Equal(HttpStatusCode.Forbidden, (await editor.SendAsync(HttpMethod.Post, "/v1/persons", rebind with { Email = "eve@example.test" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.SendAsync(HttpMethod.Put, $"/v1/persons/{person.Id}", rebind)).StatusCode);
        await As(TestUsers.Pipeline).SendOkAsync<PersonDeactivationResponse>(HttpMethod.Post, $"/v1/persons/{person.Id}/deactivation", new PersonDeactivationRequest("HR-2"));
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.SendAsync(HttpMethod.Put, $"/v1/persons/{person.Id}", new PersonRequest(person.DisplayName, person.Email, null, null, true))).StatusCode);
        var import = await editor.ImportAsync("persons: [ { displayName: Eve, email: eve@example.test, identityProviderId: idp, identityProviderSubject: approver-1 } ]");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, import.StatusCode);
        Assert.Contains("person.sync_required", await import.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var renamed = await editor.SendOkAsync<PersonResponse>(HttpMethod.Put, $"/v1/persons/{person.Id}", new PersonRequest("Dana R", person.Email, null, null, false));
        var bound = await As(TestUsers.IdentityAdmin).SendOkAsync<PersonResponse>(HttpMethod.Put, $"/v1/persons/{person.Id}", new PersonRequest("Dana R", person.Email, "idp", "dana-subject", false));
        Assert.Equal(("Dana R", "dana-subject"), (renamed.DisplayName, bound.IdentityProviderSubject));
    }

    /// <summary>
    /// Posts an approval as the user and returns the violation codes of the expected 422.
    /// </summary>
    private async Task<IReadOnlyList<string>> RefusedAsync(TestUser user, string url, object? body)
    {
        var response = await As(user).SendAsync(HttpMethod.Post, url, body);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return await response.ViolationCodesAsync();
    }
}
