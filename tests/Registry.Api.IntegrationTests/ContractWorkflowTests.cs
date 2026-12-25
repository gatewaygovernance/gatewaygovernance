using System.Net;
using Npgsql;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.AccessContracts;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// The access-contract change workflow (registry-audit-trail): pipeline submit, compliance review, independent approval,
/// and database-enforced immutability and separation of duties.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ContractWorkflowTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>The full workflow yields an enforceable, versioned contract with a complete approval chain.</summary>
    [Fact]
    public async Task Workflow_ProducesEnforceableContract()
    {
        var (agentId, serverKey) = await SetupAsync("wf");

        var approved = await Scenario.ApprovedContractAsync(agentId, serverKey);

        Assert.Equal(ContractStatus.Approved, approved.Status);
        Assert.True(approved.IsEnforceable);
        Assert.Equal(1, approved.Version);
        Assert.Equal(new[] { "created", "submitted", "reviewed", "approved" }, approved.History.Select(h => h.Action));
        Assert.Equal(
            new[] { TestUsers.Pipeline.Subject, TestUsers.ComplianceReviewer.Subject, TestUsers.Approver.Subject },
            new[] { approved.SubmittedBy, approved.ReviewedBy, approved.ApprovedBy });
    }

    /// <summary>A person holding both pipeline and reviewer roles cannot review what they submitted.</summary>
    [Fact]
    public async Task Submitter_CannotReview()
    {
        var (agentId, serverKey) = await SetupAsync("sod");
        var dual = As(new TestUser("dual", "Registry.Pipeline", "Registry.ComplianceReviewer"));
        var draft = await dual.SendOkAsync<AccessContractResponse>(
            HttpMethod.Post,
            $"/v1/agents/{agentId}/contracts",
            new ContractTermsRequest([new ContractGrantDto("pharmacy_user", serverKey, ScenarioBuilder.PhiTool, ["claims"], null)], DateTimeOffset.UtcNow, null, null));
        await dual.SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");

        var response = await dual.SendAsync(HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new ReviewRequest(true, null));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("sod.reviewer_is_submitter", await response.ViolationCodesAsync());
    }

    /// <summary>The pending list holds contracts that wait for a review or an approval, and nothing before or after that.</summary>
    [Fact]
    public async Task Pending_ListsContractsAwaitingADecision()
    {
        var (agentId, serverKey) = await SetupAsync("pend");
        async Task<ContractStatus?> PendingAsync() =>
            (await As(TestUsers.Reader).SendOkAsync<List<AccessContractResponse>>(HttpMethod.Get, "/v1/contracts/pending")).SingleOrDefault(c => c.AgentId == agentId)?.Status;

        var draft = await Scenario.DraftContractAsync(agentId, serverKey);
        Assert.Null(await PendingAsync());
        await As(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
        Assert.Equal(ContractStatus.PendingReview, await PendingAsync());
        await As(TestUsers.ComplianceReviewer).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new ReviewRequest(true, null));
        Assert.Equal(ContractStatus.Reviewed, await PendingAsync());
        await As(TestUsers.Approver).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/approval", new ApprovalDecisionRequest(true, null));
        Assert.Null(await PendingAsync());
    }

    /// <summary>Editors cannot author contracts in pipeline-only mode.</summary>
    [Fact]
    public async Task Editor_CannotCreateContract()
    {
        var (agentId, serverKey) = await SetupAsync("ed");

        var response = await As(TestUsers.Editor).SendAsync(
            HttpMethod.Post,
            $"/v1/agents/{agentId}/contracts",
            new ContractTermsRequest([new ContractGrantDto("pharmacy_user", serverKey, ScenarioBuilder.PhiTool, ["claims"], null)], DateTimeOffset.UtcNow, null, null));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>The database refuses content changes to approved contracts and any deletion of contract history.</summary>
    [Theory]
    [InlineData("""UPDATE access_contracts SET "AgentCallsPerMinute" = 100000""")]
    [InlineData("DELETE FROM access_contracts")]
    public async Task ApprovedContract_IsImmutableInDatabase(string sql)
    {
        var (agentId, serverKey) = await SetupAsync("imm");
        await Scenario.ApprovedContractAsync(agentId, serverKey);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
    }

    /// <summary>
    /// A migration shadow period is part of the reviewed terms: capped at 14 days, and not extendable in the database
    /// once submitted.
    /// </summary>
    [Fact]
    public async Task ShadowPeriod_IsCapped_AndImmutable()
    {
        var (agentId, serverKey) = await SetupAsync("shadow");

        var tooLong = await As(TestUsers.Pipeline).SendAsync(HttpMethod.Post, $"/v1/agents/{agentId}/contracts", ScenarioBuilder.Terms(serverKey, DateTimeOffset.UtcNow.AddDays(30)));
        await Scenario.ApprovedContractAsync(agentId, serverKey, DateTimeOffset.UtcNow.AddDays(7));
        var extend = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(ExtendShadowSql));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, extend.SqlState);
    }

    /// <summary>The database check constraint rejects an approver equal to the submitter even if application checks were bypassed.</summary>
    [Fact]
    public async Task SeparationOfDuties_IsEnforcedByDatabase()
    {
        var (agentId, serverKey) = await SetupAsync("ck");
        await Scenario.ApprovedContractAsync(agentId, serverKey);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("""UPDATE access_contracts SET "ApprovedBy" = "SubmittedBy" """));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
    }

    /// <summary>A new version can be diffed against the previous one.</summary>
    [Fact]
    public async Task Versions_AreMonotonicAndDiffable()
    {
        var (agentId, serverKey) = await SetupAsync("diff");
        var v1 = await Scenario.ApprovedContractAsync(agentId, serverKey);
        var v2 = await Scenario.DraftContractAsync(agentId, serverKey);

        var diff = await As(TestUsers.Reader).SendOkAsync<ContractDiffResponse>(HttpMethod.Get, $"/v1/contracts/{v2.Id}/diff?against={v1.Id}");

        Assert.Equal(2, v2.Version);
        Assert.Equal(1, diff.FromVersion);
        Assert.Single(diff.Unchanged);
    }

    private const string ExtendShadowSql = """UPDATE access_contracts SET "ShadowUntil" = now() + interval '1 year'""";

    /// <summary>
    /// Creates an active PHI server and a registered agent; returns their ids.
    /// </summary>
    private async Task<(Guid AgentId, string ServerKey)> SetupAsync(string suffix)
    {
        var owner = await Scenario.PersonAsync($"owner-{suffix}@example.test");
        var server = await Scenario.ActiveServerAsync($"claims-{suffix}", owner.Id);
        var editor = As(TestUsers.Editor);
        var theme = await editor.CreateThemeAsync($"Theme {suffix}");
        var vendor = await editor.CreateVendorAsync($"Vendor {suffix}", "baa");
        var agent = await editor.RegisterAgentAsync(
            RegistryApiDriver.AgentRequestFor($"agent-{suffix}", owner.Id, theme.Id, vendor.Id, "phi", 1, $"spn-{suffix}"));
        return (agent.Id, server.Key);
    }
}
