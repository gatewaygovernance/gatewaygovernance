using System.Net;
using System.Text;
using Agent.Sdk.Conformance;
using Agent.Sdk.Handoff;
using Agent.Sdk.Identity;
using Agent.Sdk.Loop;
using Agent.Sdk.Prompts;
using Agent.Sdk.Testing;
using Agent.Sdk.Tests.Infrastructure;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.Tests;

/// <summary>
/// Handoffs and the building blocks: a failed delivery falls back at once, an acknowledged handoff does not fall
/// back, the workload credential uses no secret, and the options and the conformance scan refuse unsafe agents.
/// </summary>
public sealed class HandoffAndPrimitiveTests : IAsyncLifetime
{
    private readonly ReferenceAgent _agent = new();

    /// <summary>When the channel cannot take the handoff, the fallback runs at once: the user is never left waiting on nothing.</summary>
    [Fact]
    public async Task FailedDeliveries_FallBackAtOnce()
    {
        _agent.Channel.Down = true;
        _agent.Llm.CallTool("request_human_handoff", """{"reason":"user_request"}""");

        var result = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Member), "fd", "I want a person.");

        Assert.Equal((TurnStatuses.Closed, HandoffTriggers.UserRequest), (result.Status, result.Reason));
        Assert.Contains(result.HandoffId!, result.Notice, StringComparison.Ordinal);
    }

    /// <summary>An acknowledged handoff waits for its person and does not fall back at its SLA.</summary>
    [Fact]
    public async Task AcknowledgedHandoffs_DoNotFallBack()
    {
        var member = _agent.PersonToken(ReferenceAgent.Member);
        using var client = _agent.Client(member);
        var handoff = await (await client.PostAsync("/v1/conversations/ack/handoff", null)).Content.ReadAsStringAsync();
        var id = System.Text.Json.JsonDocument.Parse(handoff).RootElement.GetProperty("handoffId").GetString();
        using var staff = _agent.Client(_agent.StaffToken(ReferenceAgent.Support, "staff-1", "member-services"));

        var acknowledged = await staff.PostAsync($"/v1/handoffs/{id}/acknowledgement", null);
        _agent.Clock.Advance(TimeSpan.FromMinutes(10));
        var fellBack = await _agent.Handoffs.SweepAsync();
        var state = await (await client.GetAsync("/v1/conversations/ack")).Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NoContent, acknowledged.StatusCode);
        Assert.Equal(0, fellBack);
        Assert.Contains("handedoff", state, StringComparison.Ordinal);
    }

    /// <summary>
    /// A staff action needs the handoff's receiving role and never comes from the person the handoff is for, even with
    /// a staff persona; a served persona is not staff.
    /// </summary>
    [Fact]
    public async Task StaffActions_NeedTheReceivingRole_AndNeverTheSubject()
    {
        using var member = _agent.Client(_agent.PersonToken(ReferenceAgent.Member, subject: "m-1"));
        var raised = await (await member.PostAsync("/v1/conversations/own/handoff", null)).Content.ReadAsStringAsync();
        var id = System.Text.Json.JsonDocument.Parse(raised).RootElement.GetProperty("handoffId").GetString();
        async Task<(HttpStatusCode, string)> Resume(string token)
        {
            using var client = _agent.Client(token);
            using var response = await client.PostAsync($"/v1/handoffs/{id}/resumption", null);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var served = await Resume(_agent.StaffToken(ReferenceAgent.Staff, "staff-2", "member-services"));
        var self = await Resume(_agent.StaffToken(ReferenceAgent.Support, "m-1", "member-services"));
        var otherRole = await Resume(_agent.StaffToken(ReferenceAgent.Support, "staff-3", "pharmacy-support"));
        var receiving = await Resume(_agent.StaffToken(ReferenceAgent.Support, "staff-4", "member-services"));

        Assert.Equal(HttpStatusCode.Forbidden, served.Item1);
        Assert.Equal(HttpStatusCode.Forbidden, self.Item1);
        Assert.Contains("handoff_own", self.Item2, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, otherRole.Item1);
        Assert.Contains("handoff_role_required", otherRole.Item2, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, receiving.Item1);
        await _agent.AuditEventAsync(e => e.Reason == "refused:resume:ownhandoff" && e.ActorId == "people:m-1");
    }

    /// <summary>Deleting a person's context also takes their name off every handoff record, and closes one still waiting.</summary>
    [Fact]
    public async Task DeletedContext_AnonymizesHandoffs()
    {
        using var member = _agent.Client(_agent.PersonToken(ReferenceAgent.Member, subject: "m-del"));
        var raised = await (await member.PostAsync("/v1/conversations/del/handoff", null)).Content.ReadAsStringAsync();
        var id = System.Text.Json.JsonDocument.Parse(raised).RootElement.GetProperty("handoffId").GetString()!;

        var deleted = System.Text.Json.JsonDocument.Parse(await (await member.DeleteAsync("/v1/me/context")).Content.ReadAsStringAsync()).RootElement;
        var record = await _agent.Handoffs.GetAsync(id);
        using var staff = _agent.Client(_agent.StaffToken(ReferenceAgent.Support, "staff-5", "member-services"));
        var resumed = await staff.PostAsync($"/v1/handoffs/{id}/resumption", null);

        Assert.Equal(1, deleted.GetProperty("handoffs").GetInt32());
        Assert.Equal((string.Empty, string.Empty, HandoffState.Closed), (record!.SubjectKey, record.ConversationId, record.State));
        Assert.Equal(HttpStatusCode.NotFound, resumed.StatusCode);
    }

    /// <summary>A staff persona is never served: startup refuses a configured route for one, and a contract route for one is ignored.</summary>
    [Fact]
    public async Task StaffPersonas_AreNeverServed()
    {
        var channels = new Dictionary<string, HandoffChannelOptions> { ["queue"] = new() { Endpoint = new Uri("https://queue.test/") } };
        var overlapping = new HandoffOptions { StaffPersonas = ["p"], Channels = channels, Source = HandoffRouteSource.Configuration, Routes = [new HandoffRoute { Persona = "p", Role = "r", Channel = "queue" }] };
        _agent.Registry.Route(ReferenceAgent.Support, "member-services", "member-services");

        var turn = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Support), "sp", "Hello");

        Assert.Contains("staff persona", Assert.Throws<InvalidOperationException>(() => overlapping.Validate(isDevelopment: true)).Message, StringComparison.Ordinal);
        Assert.Equal((TurnStatuses.Refused, "persona_not_served"), (turn.Status, turn.Reason));
    }

    /// <summary>The payload carries what a person needs to continue, with the transcript only where the route allows it.</summary>
    [Fact]
    public async Task Payloads_CarryTheTaskForThePerson()
    {
        _agent.Llm.CallTool("request_human_handoff", """{"reason":"low_confidence"}""");

        var result = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff), "pl", "Is this drug interaction safe?");

        var (payload, authorization) = Assert.Single(_agent.Channel.Received);
        Assert.Equal((HandoffTriggers.LowConfidence, "pharmacy-support", "people:person-pharmacy_user"), (payload.Trigger, payload.Role, payload.Subject));
        Assert.Equal("Is this drug interaction safe?", payload.OpenTask);
        Assert.NotNull(payload.Transcript);
        Assert.Equal(result.TraceId, payload.TraceId);
        Assert.StartsWith("Bearer agent-token-", authorization, StringComparison.Ordinal);
    }

    /// <summary>Routes come from the contract, read with the agent's own registry token (ADR-0021).</summary>
    [Fact]
    public async Task Routes_ComeFromTheContract()
    {
        _agent.Llm.CallTool("request_human_handoff", """{"reason":"user_request"}""");

        var result = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff), "rc", "Please get me a person.");

        Assert.Equal(TurnStatuses.HandedOff, result.Status);
        Assert.Equal("pharmacy-support", Assert.Single(_agent.Channel.Received).Payload.Role);
        Assert.Contains($"Bearer {TestAgentCredential.TokenFor("api://registry/.default")}", _agent.Registry.Authorizations);
    }

    /// <summary>From tier 3, a persona whose route does not reach a person in real time is not served.</summary>
    [Fact]
    public async Task HigherTiers_NeedRealTimeRoutes()
    {
        _agent.Registry.RiskTier = 3;
        _agent.Registry.Route(ReferenceAgent.Member, "member-services", "member-services", realTime: true);

        var staff = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff), "rt1", "Hello");
        var member = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Member), "rt2", "Hello");

        Assert.Equal((TurnStatuses.Refused, "persona_not_served"), (staff.Status, staff.Reason));
        Assert.Equal(TurnStatuses.Completed, member.Status);
    }

    /// <summary>Without its routes the agent does not run a turn it might not be able to hand to a person.</summary>
    [Fact]
    public async Task UnreadableRoutes_FailClosed()
    {
        _agent.Registry.Down = true;

        var result = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff), "rd", "Hello");

        Assert.Equal((TurnStatuses.Failed, "handoff_routes_unavailable"), (result.Status, result.Reason));
        Assert.Empty(_agent.Llm.Requests);
    }

    /// <summary>The workload credential exchanges the projected token; there is no secret anywhere in the request.</summary>
    [Fact]
    public async Task WorkloadCredential_UsesTheProjectedToken()
    {
        var file = Path.GetTempFileName();
        await File.WriteAllTextAsync(file, "projected-workload-jwt");
        var endpoint = new RecordingTokenEndpoint();
        var credential = new FederatedWorkloadCredential(
            Options.Create(new WorkloadIdentityOptions { TokenEndpoint = new Uri("https://idp.test/token"), ClientId = "agent-client", FederatedTokenFile = file }),
            new SingleClientFactory(endpoint),
            TimeProvider.System);

        var first = await credential.GetTokenAsync("api://llm-gateway/.default", CancellationToken.None);
        var second = await credential.GetTokenAsync("api://llm-gateway/.default", CancellationToken.None);
        File.Delete(file);

        Assert.Equal(("issued-token", "issued-token", 1), (first, second, endpoint.Bodies.Count));
        var body = endpoint.Bodies.Single();
        Assert.Contains("client_assertion=projected-workload-jwt", body, StringComparison.Ordinal);
        Assert.Contains("grant_type=client_credentials", body, StringComparison.Ordinal);
        Assert.DoesNotContain("client_secret", body, StringComparison.Ordinal);
    }

    /// <summary>Bounds cannot be raised past their ceilings; gateways need HTTPS; state needs a key outside Development.</summary>
    [Fact]
    public void UnsafeOptions_AreRefused()
    {
        Assert.Throws<InvalidOperationException>(() => new TurnBounds { MaxToolIterations = 100 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new TurnBounds { Timeout = TimeSpan.FromHours(1) }.Validate());
        Assert.Throws<InvalidOperationException>(() => new GatewayEndpoint { Endpoint = new Uri("http://llm.test/"), Scope = "s" }.Validate("LlmGateway", isDevelopment: false));
        Assert.Throws<InvalidOperationException>(() => new ConversationOptions().Validate(isDevelopment: false));
        Assert.Throws<InvalidOperationException>(() => new ConversationOptions { Ttl = TimeSpan.FromDays(7), EncryptionKey = Convert.ToBase64String(new byte[32]) }.Validate(false));
        var channels = new Dictionary<string, HandoffChannelOptions> { ["queue"] = new() { Endpoint = new Uri("https://queue.test/") } };
        Assert.Throws<InvalidOperationException>(() => new HandoffOptions { StaffPersonas = ["s"], Channels = channels, Source = HandoffRouteSource.Configuration, Routes = [new HandoffRoute { Persona = "p", Role = "r", Channel = "queue" }] }.Validate(isDevelopment: false));
        Assert.Throws<InvalidOperationException>(() => new HandoffOptions { StaffPersonas = ["s"], Channels = channels, Source = HandoffRouteSource.Configuration, Routes = [new HandoffRoute { Persona = "p", Role = "r", Channel = "missing" }] }.Validate(isDevelopment: true));
        Assert.Throws<InvalidOperationException>(() => new HandoffOptions { StaffPersonas = ["s"], Channels = channels }.Validate(isDevelopment: false));
    }

    /// <summary>Outside Development, the prompt store and every handoff channel are reached over HTTPS only.</summary>
    [Fact]
    public void PlainHttpEndpoints_AreRefusedOutsideDevelopment()
    {
        var channels = new Dictionary<string, HandoffChannelOptions> { ["queue"] = new() { Endpoint = new Uri("http://queue.test/") } };
        var handoff = new HandoffOptions { StaffPersonas = ["s"], Channels = channels, Registry = new() { Endpoint = new Uri("https://registry.test/"), Scope = "s" } };
        var prompts = new PromptStoreOptions { Endpoint = new Uri("http://prompts.test/"), Scope = "s" };

        Assert.Contains("HTTPS", Assert.Throws<InvalidOperationException>(() => handoff.Validate(isDevelopment: false)).Message, StringComparison.Ordinal);
        Assert.Contains("HTTPS", Assert.Throws<InvalidOperationException>(() => prompts.Validate(isDevelopment: false)).Message, StringComparison.Ordinal);
        handoff.Validate(isDevelopment: true);
        prompts.Validate(isDevelopment: true);
    }

    /// <summary>The release-gate scan flags provider SDKs, second frameworks, direct tool clients and vector stores; the reference agent passes.</summary>
    [Theory]
    [InlineData("OpenAI", "a model provider SDK")]
    [InlineData("Anthropic.SDK", "a model provider SDK")]
    [InlineData("Microsoft.SemanticKernel.Core", "a second agent framework")]
    [InlineData("ModelContextProtocol.Core", "tools are reached through the SDK's MCP gateway client only")]
    [InlineData("Qdrant.Client", "retrieval is an MCP tool")]
    [InlineData("Azure.Identity", "the agent authenticates only through the SDK's workload identity")]
    public void ConformanceScan_FindsForbiddenReferences(string reference, string rule)
    {
        Assert.StartsWith(rule, Assert.Single(AgentConformance.Check([reference, "System.Runtime"])), StringComparison.Ordinal);
        Assert.Empty(AgentConformance.Check(typeof(Program).Assembly));
    }

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync() => await _agent.DisposeAsync();

    /// <summary>
    /// A token endpoint that records request bodies.
    /// </summary>
    private sealed class RecordingTokenEndpoint : HttpMessageHandler
    {
        /// <summary>Bodies received.</summary>
        public List<string> Bodies { get; } = [];

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"issued-token","expires_in":3600}""", Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>
    /// An HTTP client factory over one handler.
    /// </summary>
    /// <param name="handler">Handler.</param>
    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        /// <inheritdoc />
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
