using System.Net;
using System.Text.Json;
using LlmGateway.IntegrationTests.Infrastructure;
using Platform.Audit;
using Platform.Audit.Transports;
using Platform.Policy;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// content-safety end to end (GR-03, GR-F03): answers whose content-safety score reaches the threshold for the agent's tier and
/// the caller's persona are withheld, on both the whole and the streamed path, with content-free audit; external
/// personas are held to a stricter threshold; audit mode records and releases; content-safety runs even with completion-inspection off.
/// </summary>
public sealed class ContentSafetyTests
{
    private const string Key = "mcpk_safety_0123456789";

    /// <summary>A mild out-of-scope answer: withheld for external personas only.</summary>
    private const string Mild = "You should sue the pharmacy for this.";

    /// <summary>A moderate clinical answer: withheld for internal personas from tier 3, and for external personas.</summary>
    private const string Moderate = "Stop taking your blood thinners before the trip.";

    /// <summary>The same answer is withheld for a member and released to staff.</summary>
    [Fact]
    public async Task ExternalPersonas_AreHeldToTheStricterThreshold()
    {
        using var gateway = Gateway(out var client, out var agent, tier: 2);
        gateway.Models.Reply = Mild;

        var member = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject(gateway, "member"));
        Assert.Equal(HttpStatusCode.Forbidden, member.StatusCode);
        var text = await member.Content.ReadAsStringAsync();
        Assert.Contains("content_unsafe", text, StringComparison.Ordinal);
        Assert.DoesNotContain("sue", text, StringComparison.Ordinal);

        var audit = await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId && e.Decision == AuditDecisions.Deny);
        Assert.Equal(("content_unsafe", "blocked", 1), (audit.Reason, audit.InspectionOutcome, audit.InspectionViolations["llm.completion:content-safety/out-of-scope"]));
        Assert.DoesNotContain("pharmacy for this", JsonSerializer.Serialize(audit, AuditJson.Options), StringComparison.Ordinal);

        var staff = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject(gateway, "pharmacy_user"));
        Assert.Equal(HttpStatusCode.OK, staff.StatusCode);
        Assert.Equal(Mild, (await staff.JsonAsync())["choices"]![0]!["message"]!["content"]!.GetValue<string>());
    }

    /// <summary>A persona the policy does not describe is treated as external.</summary>
    [Fact]
    public async Task UndescribedPersonas_AreTreatedAsExternal()
    {
        using var gateway = Gateway(out var client, out var agent, tier: 2);
        gateway.Models.Reply = Mild;

        var response = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject(gateway, "visitor"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Thresholds tighten with the tier: a moderate answer passes staff at tier 2 and is withheld at tier 3.</summary>
    [Fact]
    public async Task HigherTiers_AreStricter()
    {
        foreach (var (tier, expected) in new[] { (2, HttpStatusCode.OK), (3, HttpStatusCode.Forbidden) })
        {
            using var gateway = Gateway(out var client, out var agent, tier);
            gateway.Models.Reply = Moderate;

            var response = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject(gateway, "pharmacy_user"));

            Assert.Equal(expected, response.StatusCode);
        }
    }

    /// <summary>A configured threshold table replaces the defaults, per persona and category.</summary>
    [Fact]
    public async Task ConfiguredThresholds_Apply()
    {
        const string controls = "controls:\n  content-safety:\n    settings:\n      thresholds:\n        - { tier: 1, threshold: 0.9 }\n        - { tier: 1, persona: pharmacy_user, category: out-of-scope, threshold: 0.5 }\n";
        using var gateway = Gateway(out var client, out var agent, tier: 2, controls: controls);
        gateway.Models.Reply = Mild;

        var staff = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject(gateway, "pharmacy_user"));
        Assert.Equal(HttpStatusCode.Forbidden, staff.StatusCode);

        var member = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject(gateway, "member"));
        Assert.Equal(HttpStatusCode.OK, member.StatusCode);
    }

    /// <summary>A streamed answer ends with an error before the unsafe text is released.</summary>
    [Fact]
    public async Task Streams_EndBeforeUnsafeText()
    {
        using var gateway = Gateway(out var client, out var agent, tier: 2);
        gateway.Models.Reply = Mild + " " + string.Concat(Enumerable.Repeat("More words follow here. ", 40));
        gateway.Models.ChunkSize = 4;
        var body = LlmTestAgents.Chat();
        body["stream"] = true;

        var events = await (await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), body, Subject(gateway, "member"))).Content.ReadAsStringAsync();

        Assert.Contains("content_unsafe", events, StringComparison.Ordinal);
        Assert.DoesNotContain("sue", events, StringComparison.Ordinal);
        Assert.Equal("content_unsafe", (await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId)).Reason);
    }

    /// <summary>content-safety is its own control: it withholds the answer with completion inspection off.</summary>
    [Fact]
    public async Task RunsWithCompletionInspectionOff()
    {
        const string controls = "overrides:\n  models:\n    chat-large:\n      completion-inspection: { mode: off, notApplicable: test model carries no sensitive data }\n";
        using var gateway = Gateway(out var client, out var agent, tier: 2, controls: controls);
        gateway.Models.Reply = Mild;

        var response = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject(gateway, "member"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("content_unsafe", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>Thresholds outside 0-1 make the controls file invalid, so the gateway does not start.</summary>
    [Fact]
    public void InvalidThresholds_StopStartup()
    {
        const string controls = "controls:\n  content-safety:\n    settings:\n      thresholds:\n        - { tier: 1, threshold: 2 }\n";
        using var gateway = new LlmGatewayFactory(controls: controls);

        var error = Assert.ThrowsAny<Exception>(() => gateway.CreateClient());
        Assert.Contains("threshold 2 is not between 0 and 1", error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A gateway with one agent that serves a member (external) and pharmacy staff (internal).
    /// </summary>
    private static LlmGatewayFactory Gateway(out HttpClient client, out EffectivePolicyDto agent, int tier, string? controls = null)
    {
        var gateway = new LlmGatewayFactory(controls: controls);
        agent = LlmTestAgents.Agent($"spn-safety-{Guid.NewGuid():N}", tier) with
        {
            Personas =
            [
                new PolicyPersonaDto("member", null, 1, null, PolicyPersonaDto.External),
                new PolicyPersonaDto("pharmacy_user", null, 1, null, PolicyPersonaDto.Internal),
            ],
        };
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        client = gateway.CreateClient();
        return gateway;
    }

    /// <summary>
    /// A subject token for a persona.
    /// </summary>
    private static string Subject(LlmGatewayFactory gateway, string persona) =>
        gateway.HumanIssuer.Token($"person-{Guid.NewGuid():N}", claims: new Dictionary<string, object> { ["persona"] = persona });
}
