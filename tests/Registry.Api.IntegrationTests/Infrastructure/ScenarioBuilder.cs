using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.Catalog;
using Registry.Contracts.People;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Multi-actor scenarios (each step performed by the role that owns it) so tests can reach a given state in one call:
/// an active agent, an active catalog server, or an approved contract.
/// </summary>
/// <param name="as">Returns a driver authenticated as the given user.</param>
public sealed class ScenarioBuilder(Func<TestUser, RegistryApiDriver> @as)
{
    /// <summary>Tool on the fixture server that touches PHI.</summary>
    public const string PhiTool = "claims_lookup";

    /// <summary>
    /// Creates a person to own servers or sponsor agents.
    /// </summary>
    /// <param name="email">Unique email.</param>
    /// <returns>The person.</returns>
    public Task<PersonResponse> PersonAsync(string email) => @as(TestUsers.Editor).CreatePersonAsync(email);

    /// <summary>
    /// Registers (as the pipeline) and activates (as an approver) a server with one PHI tool.
    /// </summary>
    /// <param name="key">Catalog key.</param>
    /// <param name="ownerId">Owner.</param>
    /// <param name="forwarding">Forwarding strategy.</param>
    /// <returns>The active server.</returns>
    public async Task<McpServerResponse> ActiveServerAsync(string key, Guid ownerId, CredentialForwarding forwarding = CredentialForwarding.TokenExchange)
    {
        await @as(TestUsers.Pipeline).SendOkAsync<McpServerResponse>(HttpMethod.Put, $"/v1/catalog/servers/{key}", ServerRequest(ownerId, forwarding));
        return await @as(TestUsers.Approver).SendOkAsync<McpServerResponse>(HttpMethod.Post, $"/v1/catalog/servers/{key}/activate");
    }

    /// <summary>
    /// Builds a server registration with one PHI tool.
    /// </summary>
    /// <param name="ownerId">Owner.</param>
    /// <param name="forwarding">Forwarding strategy.</param>
    /// <param name="description">Tool description (override to test screening).</param>
    /// <param name="endpoint">Endpoint URL.</param>
    /// <returns>The request.</returns>
    public static McpServerRequest ServerRequest(
        Guid ownerId,
        CredentialForwarding forwarding = CredentialForwarding.TokenExchange,
        string description = "Looks up a pharmacy claim by claim number.",
        string endpoint = "https://claims-mcp.internal/mcp") => new(
        "Claims MCP",
        endpoint,
        "1.0.0",
        ownerId,
        "api://claims-mcp",
        forwarding,
        [new ToolDto(PhiTool, description, """{"type":"object","properties":{"claimId":{"type":"string"}}}""", null, ["claims"], "claims.read", ToolAttestationStatus.Attested, Writes: false)],
        "abc123",
        DateTimeOffset.UtcNow.AddMinutes(-5));

    /// <summary>
    /// Registers a PHI agent (vendor holds a BAA), tier 1 unless given, and takes it through approval, attestation and
    /// activation. Above tier 1 the assessment is approved by every approver role.
    /// </summary>
    /// <param name="suffix">Unique suffix for names.</param>
    /// <param name="principal">Production identity principal.</param>
    /// <param name="stagingPrincipal">Optional staging identity principal of the same agent.</param>
    /// <param name="escalation">Optional alert routes.</param>
    /// <param name="riskTier">Declared risk tier.</param>
    /// <returns>The active agent.</returns>
    public async Task<AgentResponse> ActiveAgentAsync(string suffix, string principal, string? stagingPrincipal = null, IReadOnlyList<EscalationRouteDto>? escalation = null, int riskTier = 1)
    {
        var editor = @as(TestUsers.Editor);
        var approver = @as(TestUsers.Approver);
        var sponsor = await editor.CreatePersonAsync($"sponsor-{suffix}@example.test");
        var theme = await editor.CreateThemeAsync($"Theme {suffix}");
        var vendor = await editor.CreateVendorAsync($"Vendor {suffix}", "baa");
        var agent = await editor.RegisterAgentAsync(
            RegistryApiDriver.AgentRequestFor($"agent-{suffix}", sponsor.Id, theme.Id, vendor.Id, "phi", riskTier, principal, stagingPrincipal) with { Escalation = escalation });

        var assessment = await editor.SendOkAsync<RiskAssessmentResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments", new RiskAssessmentRequest(riskTier, "assessed", null));
        var approvers = riskTier == 1
            ? new[] { (TestUsers.Approver, "Registry.Approver") }
            : new[] { (TestUsers.Approver, "Registry.Approver"), (TestUsers.PrivacyApprover, "PrivacyOfficer"), (TestUsers.SecurityApprover, "SecurityOfficer") };
        foreach (var (user, role) in approvers)
        {
            await @as(user).SendOkAsync<RiskAssessmentResponse>(
                HttpMethod.Post, $"/v1/agents/{agent.Id}/risk-assessments/{assessment.Id}/approvals", new RiskApprovalRequest(role, null));
        }

        await approver.SendOkAsync<AgentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/transitions", new TransitionRequest(LifecycleState.Approved, null));
        await approver.SendOkAsync<AttestationResponse>(
            HttpMethod.Post, $"/v1/agents/{agent.Id}/attestations", new AttestationRequest("workload-identity-federation", principal, "ATT", DateTimeOffset.UtcNow.AddDays(30)));
        return await approver.SendOkAsync<AgentResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/transitions", new TransitionRequest(LifecycleState.Active, null));
    }

    /// <summary>
    /// Creates (pipeline), submits (pipeline), reviews (compliance) and approves (approver) a contract version.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="serverKey">Server granting <see cref="PhiTool"/>.</param>
    /// <param name="shadowUntil">End of a migration shadow period, if any.</param>
    /// <returns>The approved contract.</returns>
    public async Task<AccessContractResponse> ApprovedContractAsync(Guid agentId, string serverKey, DateTimeOffset? shadowUntil = null)
    {
        var draft = await DraftContractAsync(agentId, serverKey, shadowUntil);
        await @as(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
        await @as(TestUsers.ComplianceReviewer).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/review", new ReviewRequest(true, null));
        return await @as(TestUsers.Approver).SendOkAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/approval", new ApprovalDecisionRequest(true, "ok"));
    }

    /// <summary>
    /// Creates a draft contract (as the pipeline) granting <see cref="PhiTool"/> to the pharmacy_user persona.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="serverKey">Server key.</param>
    /// <param name="shadowUntil">End of a migration shadow period, if any.</param>
    /// <returns>The draft.</returns>
    public Task<AccessContractResponse> DraftContractAsync(Guid agentId, string serverKey, DateTimeOffset? shadowUntil = null) =>
        @as(TestUsers.Pipeline).SendOkAsync<AccessContractResponse>(
            HttpMethod.Post,
            $"/v1/agents/{agentId}/contracts",
            Terms(serverKey, shadowUntil));

    /// <summary>
    /// Contract terms granting <see cref="PhiTool"/> to the pharmacy_user persona, effective a minute ago.
    /// </summary>
    /// <param name="serverKey">Server key.</param>
    /// <param name="shadowUntil">End of a migration shadow period, if any.</param>
    /// <returns>The terms.</returns>
    public static ContractTermsRequest Terms(string serverKey, DateTimeOffset? shadowUntil = null) =>
        new([new ContractGrantDto("pharmacy_user", serverKey, PhiTool, ["claims"], 30)], DateTimeOffset.UtcNow.AddMinutes(-1), null, 120, shadowUntil);
}
