using System.Net;
using System.Security.Cryptography;
using System.Text;
using Agent.Sdk.Loop;
using Agent.Sdk.State;
using Agent.Sdk.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit;

namespace Agent.Sdk.Tests;

/// <summary>
/// AR-01, AR-05, AR-F06, AR-I02, AR-F12: callers are validated before anything runs; state is sealed, scoped per person
/// and audited; prompts come from the store by label, intact; every served persona has a route.
/// </summary>
public sealed class IdentityStateAndPromptTests : IAsyncLifetime
{
    private readonly ReferenceAgent _agent = new();

    /// <summary>Calls without a token, with a token for another audience, or without the API scope are refused.</summary>
    [Fact]
    public async Task UnacceptableCallers_AreRefused()
    {
        var noScope = _agent.People.Token("p", ReferenceAgent.Audience, new Dictionary<string, object> { ["persona"] = ReferenceAgent.Staff });

        var missing = await PostAsync(null);
        var wrongAudience = await PostAsync(_agent.PersonToken(ReferenceAgent.Staff, audience: "api://another-agent"));
        var unscoped = await PostAsync(noScope);

        Assert.Equal(HttpStatusCode.Unauthorized, missing);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudience);
        Assert.Equal(HttpStatusCode.Forbidden, unscoped);
        Assert.Empty(_agent.Llm.Requests);
    }

    /// <summary>A persona the agent has no handoff route for is not served (AR-F12: no one is dropped silently).</summary>
    [Fact]
    public async Task PersonasWithoutARoute_AreNotServed()
    {
        var result = await _agent.TurnAsync(_agent.PersonToken("visitor"), "p1", "Hello");

        Assert.Equal((TurnStatuses.Refused, "persona_not_served"), (result.Status, result.Reason));
    }

    /// <summary>State at rest is encrypted, keyed without the person's identifier, and audited on read and write.</summary>
    [Fact]
    public async Task State_IsSealedAndAudited()
    {
        _agent.Llm.Answer("Your claim CLM00012345 is paid.");
        await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff), "st1", "Status of CLM00012345?");

        var blobs = (InMemoryStateBlobs)_agent.Services.GetRequiredService<IStateBlobs>();
        var index = $"agent:claims-assistant:subject:{_agent.Services.GetRequiredService<SealedBlobs>().Pseudonym("people:person-pharmacy_user")}";
        var key = Assert.Single(await blobs.MembersAsync(index));
        var raw = Encoding.UTF8.GetString((await blobs.GetAsync(key))!);

        Assert.Empty(await blobs.MembersAsync($"agent:claims-assistant:subject:{ReferenceAgent.Hash("people:person-pharmacy_user")}"));
        Assert.DoesNotContain("person-pharmacy_user", key, StringComparison.Ordinal);
        Assert.DoesNotContain("CLM00012345", raw, StringComparison.Ordinal);
        await _agent.AuditEventAsync(e => e.EventType == AuditEventTypes.AgentContext && e.Reason == ContextAudit.Write && e.EntityId == "st1");
        await _agent.AuditEventAsync(e => e.EventType == AuditEventTypes.AgentContext && e.Reason == ContextAudit.Read && e.EntityId == "st1");
    }

    /// <summary>A sealed blob moved under another person's key does not decrypt.</summary>
    [Fact]
    public async Task SealedState_CannotBeMovedBetweenPeople()
    {
        var sealedBlobs = _agent.Services.GetRequiredService<SealedBlobs>();
        await sealedBlobs.SetAsync("agent:x:subject:A:c", new Conversation("c", ReferenceAgent.Staff, []), "agent:x:subject:A", TimeSpan.FromMinutes(5));
        var blob = await sealedBlobs.Blobs.GetAsync("agent:x:subject:A:c");
        await sealedBlobs.Blobs.SetAsync("agent:x:subject:B:c", blob!, "agent:x:subject:B", TimeSpan.FromMinutes(5));

        await Assert.ThrowsAnyAsync<CryptographicException>(() => sealedBlobs.GetAsync<Conversation>("agent:x:subject:B:c"));
    }

    /// <summary>Each person sees only their own conversations, even with the same conversation id.</summary>
    [Fact]
    public async Task Conversations_AreScopedPerPerson()
    {
        _agent.Llm.Answer("First.").Answer("Second.");
        await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff, subject: "alice"), "shared", "Hello from Alice");
        await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff, subject: "bob"), "shared", "Hello from Bob");

        var bobMessages = _agent.Llm.Requests.Last().Body["messages"]!.AsArray().Select(m => m!["content"]?.GetValue<string>()).ToList();

        Assert.DoesNotContain("Hello from Alice", bobMessages);
    }

    /// <summary>A new prompt version applies on the next turn without a deploy, and its version reaches the gateway (AR-I02).</summary>
    [Fact]
    public async Task PromptVersions_ApplyWithoutADeploy()
    {
        var token = _agent.PersonToken(ReferenceAgent.Staff);
        await _agent.TurnAsync(token, "pv", "One");
        _agent.Prompts.Publish("claims-assistant", "v2", "You are the claims assistant, version two.");
        var second = await _agent.TurnAsync(token, "pv", "Two");

        Assert.Equal("claims-assistant@v2", second.PromptVersion);
        Assert.Equal("claims-assistant@v2", _agent.Llm.Requests.Last().Headers["X-Prompt-Version"]);
        Assert.Equal("You are the claims assistant, version two.", _agent.Llm.Requests.Last().Body["messages"]![0]!["content"]!.GetValue<string>());
    }

    /// <summary>A prompt that fails its integrity check is not used.</summary>
    [Fact]
    public async Task TamperedPrompts_AreRefused()
    {
        _agent.Prompts.Tamper("claims-assistant");

        var result = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff), "tp", "Hello");

        Assert.Equal((TurnStatuses.Failed, "prompt_unavailable"), (result.Status, result.Reason));
        Assert.Empty(_agent.Llm.Requests);
    }

    /// <summary>Without its workload identity the agent cannot even read its routes, so it fails the turn; there is no fallback credential.</summary>
    [Fact]
    public async Task MissingWorkloadIdentity_FailsTheTurn()
    {
        _agent.Credential.Down = true;

        var result = await _agent.TurnAsync(_agent.PersonToken(ReferenceAgent.Staff), "wi", "Hello");

        Assert.Equal((TurnStatuses.Failed, "handoff_routes_unavailable"), (result.Status, result.Reason));
        Assert.Empty(_agent.Llm.Requests);
    }

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync() => await _agent.DisposeAsync();

    /// <summary>
    /// Posts a turn with an optional token and returns the status.
    /// </summary>
    private async Task<HttpStatusCode> PostAsync(string? token)
    {
        using var client = _agent.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var response = await client.PostAsync("/v1/conversations/x/turns", new StringContent("""{"message":"hi"}""", Encoding.UTF8, "application/json"));
        return response.StatusCode;
    }
}
