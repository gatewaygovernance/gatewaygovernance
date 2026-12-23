using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LlmGateway.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit;
using Platform.Audit.Transports;
using Platform.Policy;
using Platform.State.Enforcement;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// ADR-0017 slice 2 end to end: identity (virtual keys and workload tokens), policy, enforcement, routing through the
/// allowlist, the openai-compatible adapter with same-model failover, the OpenAI error shape, and content-free audit.
/// </summary>
public sealed class ChatCompletionTests
{
    private const string Key = "mcpk_test_key_0123456789";

    /// <summary>A virtual key routes through the allowlist with the gateway's own provider credential, and the call is audited without content.</summary>
    [Fact]
    public async Task VirtualKey_RoutesWithTheGatewaysCredential_AndAuditsWithoutContent()
    {
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent("spn-claims");
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();

        var response = await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat(content: "Summarise claim C-1 for member 4411."));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.JsonAsync();
        Assert.Equal($"{LlmGatewayFactory.ChatModel}@{LlmGatewayFactory.ChatVersion}", body["model"]!.GetValue<string>());
        Assert.Equal(gateway.Models.Reply, body["choices"]![0]!["message"]!["content"]!.GetValue<string>());
        Assert.Equal(19, body["usage"]!["total_tokens"]!.GetValue<int>());

        var (endpoint, upstream, upstreamBody) = Assert.Single(gateway.Models.Received);
        Assert.Equal(LlmGatewayFactory.PrimaryEndpoint, endpoint);
        Assert.Equal($"Bearer {LlmGatewayFactory.ProviderKey}", upstream.Headers.Authorization!.ToString());
        Assert.Equal("vendor-chat-large", upstreamBody["model"]!.GetValue<string>());
        Assert.Equal(512, upstreamBody["max_tokens"]!.GetValue<int>());

        var audit = await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId);
        Assert.Equal((AuditDecisions.Allow, "virtual-key", "chat", "system"), (audit.Decision, audit.CredentialKind, audit.Operation, audit.Persona));
        Assert.StartsWith("sha256:", audit.CredentialId, StringComparison.Ordinal);
        Assert.Equal((LlmGatewayFactory.ChatModel, LlmGatewayFactory.ChatVersion, "openai-compatible/eu-west"), (audit.Model, audit.ModelVersion, audit.ProviderBinding));
        Assert.Equal((12L, 7L), (audit.InputTokens!.Value, audit.OutputTokens!.Value));
        var json = JsonSerializer.Serialize(audit, AuditJson.Options);
        Assert.DoesNotContain("4411", json, StringComparison.Ordinal);
        Assert.DoesNotContain(gateway.Models.Reply, json, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, json, StringComparison.Ordinal);
    }

    /// <summary>Missing, unknown and revoked credentials are refused in the OpenAI error shape.</summary>
    [Fact]
    public async Task Credentials_AreRequired_AndRevokedKeysAreRefused()
    {
        using var gateway = new LlmGatewayFactory();
        gateway.Registry.Register(LlmTestAgents.Agent("spn-revoke"), [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();

        var missing = await client.SendAsync("/v1/chat/completions", null, LlmTestAgents.Chat());
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        var error = (await missing.JsonAsync())["error"]!;
        Assert.Equal(("authentication_error", "credential_missing"), (error["type"]!.GetValue<string>(), error["code"]!.GetValue<string>()));

        var unknown = await client.SendAsync("/v1/chat/completions", "mcpk_unknown", LlmTestAgents.Chat());
        Assert.Equal("credential_invalid", (await unknown.JsonAsync())["error"]!["code"]!.GetValue<string>());
        var refusedKey = await gateway.AuditEventAsync(e => e.Reason == "credential_invalid");
        Assert.Equal(Platform.Audit.AuditDecisions.Deny, refusedKey.Decision);
        Assert.Equal(LlmGateway.Pipeline.Credentials.VirtualKey.Fingerprint("mcpk_unknown"), refusedKey.CredentialId);
        Assert.True(await Eventually(() => gateway.Siem.Delivered.Any(e => e.EventId == refusedKey.EventId)));

        gateway.Registry.Revoke(Key);
        var revoked = await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat());
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Empty(gateway.Models.Received);
    }

    /// <summary>Only allowlisted catalog keys and versions route; a raw vendor id never does.</summary>
    [Fact]
    public async Task Models_RouteOnlyThroughTheAllowlist()
    {
        using var gateway = new LlmGatewayFactory();
        gateway.Registry.Register(LlmTestAgents.Agent("spn-routing"), [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();

        foreach (var model in new[] { LlmGatewayFactory.EmbedModel, "vendor-chat-large", $"{LlmGatewayFactory.ChatModel}@2020-01-01" })
        {
            var refused = await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat(model));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("model_not_allowed", (await refused.JsonAsync())["error"]!["code"]!.GetValue<string>());
        }

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat($"{LlmGatewayFactory.ChatModel}@{LlmGatewayFactory.ChatVersion}"))).StatusCode);
        Assert.Single(gateway.Models.Received);

        var models = await (await client.SendAsync("/v1/models", Key)).JsonAsync();
        Assert.Equal(
            [LlmGatewayFactory.ChatModel, $"{LlmGatewayFactory.ChatModel}@{LlmGatewayFactory.ChatVersion}"],
            models["data"]!.AsArray().Select(m => m!["id"]!.GetValue<string>()));
    }

    /// <summary>Unknown fields, provider-hosted tools, provider-side state and uninspectable content are refused before the provider is called.</summary>
    [Fact]
    public async Task Requests_AreValidated_BeforeTheProviderIsCalled()
    {
        using var gateway = new LlmGatewayFactory();
        gateway.Registry.Register(LlmTestAgents.Agent("spn-validate"), [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();

        var cases = new (Action<JsonObject> Change, string Code)[]
        {
            (b => b["logit_bias"] = new JsonObject(), "request_invalid"),
            (b => b["tools"] = new JsonArray(new JsonObject { ["type"] = "web_search" }), "feature_refused"),
            (b => b["store"] = true, "feature_refused"),
            (b => b["messages"]!.AsArray().Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "https://x.test/a.png" } }),
            }), "modality_refused"),
            (b => b["max_tokens"] = 100_000, "output_limit_exceeded"),
        };
        foreach (var (change, code) in cases)
        {
            var body = LlmTestAgents.Chat();
            change(body);
            var response = await client.SendAsync("/v1/chat/completions", Key, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(code, (await response.JsonAsync())["error"]!["code"]!.GetValue<string>());
        }

        Assert.Empty(gateway.Models.Received);
    }

    /// <summary>workload-identity: a high-tier agent must use workload identity; its workload token works.</summary>
    [Fact]
    public async Task HighTierAgents_MustUseWorkloadIdentity()
    {
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent("spn-tier3", tier: 3);
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();

        var withKey = await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat());
        Assert.Equal(HttpStatusCode.Forbidden, withKey.StatusCode);
        Assert.Equal("workload_identity_required", (await withKey.JsonAsync())["error"]!["code"]!.GetValue<string>());

        var subject = gateway.HumanIssuer.Token("nurse-7", claims: new Dictionary<string, object> { ["persona"] = "clinician" });
        var withToken = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), subject);
        Assert.Equal(HttpStatusCode.OK, withToken.StatusCode);

        var audit = await gateway.AuditEventAsync(e => e.Decision == AuditDecisions.Allow && e.AgentId == agent.AgentId);
        Assert.Equal(("workload", "agents", "nurse-7", "clinician"), (audit.CredentialKind, audit.AgentProvider, audit.SubjectId, audit.Persona));
        Assert.Null(audit.CredentialId);
    }

    /// <summary>persona-assurance: the subject must authenticate at the persona's AAL; MFA meets AAL2.</summary>
    [Fact]
    public async Task Subject_MustMeetPersonaAssurance()
    {
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent("spn-assurance") with { Personas = [new PolicyPersonaDto("clinician", null, 2, null)] };
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();
        string Subject(params string[] amr) => gateway.HumanIssuer.Token("nurse-8", claims: new Dictionary<string, object> { ["persona"] = "clinician", ["amr"] = amr });

        var weak = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject("pwd"));
        Assert.Equal(HttpStatusCode.Forbidden, weak.StatusCode);
        Assert.Equal("assurance_insufficient", (await weak.JsonAsync())["error"]!["code"]!.GetValue<string>());

        var strong = await client.SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), Subject("pwd", "mfa"));
        Assert.Equal(HttpStatusCode.OK, strong.StatusCode);
    }

    /// <summary>LG-F02: a persona's ceiling applies on top of the agent's; calls for other personas are not counted against it.</summary>
    [Fact]
    public async Task PersonaCeiling_LimitsThatPersonaOnly()
    {
        using var gateway = new LlmGatewayFactory(controls: "controls:\n  rate-limits:\n    settings:\n      personas:\n        clinician: { requestsPerMinute: 1 }\n");
        var agent = LlmTestAgents.Agent("spn-persona-ceiling");
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();
        var workload = gateway.AgentIssuer.Token(agent.PrincipalId);
        string Clinician() => gateway.HumanIssuer.Token($"nurse-{Guid.NewGuid():N}", claims: new Dictionary<string, object> { ["persona"] = "clinician" });

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", workload, LlmTestAgents.Chat(), Clinician())).StatusCode);
        var limited = await client.SendAsync("/v1/chat/completions", workload, LlmTestAgents.Chat(), Clinician());
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("rate_limited", (await limited.JsonAsync())["error"]!["code"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", workload, LlmTestAgents.Chat())).StatusCode);
    }

    /// <summary>session-limit: a person who authenticated longer ago than the agent's tier allows is refused.</summary>
    [Fact]
    public async Task StaleAuthentication_IsRefused()
    {
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent("spn-session-limit") with { TierRequirements = new PolicyTierRequirementsDto(false, 30) };
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var stale = gateway.HumanIssuer.Token("nurse-9", claims: new Dictionary<string, object> { ["persona"] = "clinician", ["auth_time"] = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds() });

        var response = await gateway.CreateClient().SendAsync("/v1/chat/completions", gateway.AgentIssuer.Token(agent.PrincipalId), LlmTestAgents.Chat(), stale);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("session_limit_exceeded", (await response.JsonAsync())["error"]!["code"]!.GetValue<string>());
    }

    /// <summary>A failing binding fails over to another binding of the same model; a refusal is not retried and its body is not relayed.</summary>
    [Fact]
    public async Task Upstream_FailsOverWithinTheModel_AndNeverRelaysProviderBodies()
    {
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent("spn-failover");
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();

        gateway.Models.Failing[LlmGatewayFactory.PrimaryEndpoint] = HttpStatusCode.ServiceUnavailable;
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat())).StatusCode);
        var served = await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId);
        Assert.Equal("openai-compatible/us-east", served.ProviderBinding);
        Assert.True(served.FailedOver);

        gateway.Models.Failing[LlmGatewayFactory.PrimaryEndpoint] = HttpStatusCode.BadRequest;
        var refused = await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat());
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        var text = await refused.Content.ReadAsStringAsync();
        Assert.Contains("upstream_error", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret prompt", text, StringComparison.Ordinal);
        Assert.Equal(1, gateway.Models.Received.Count(r => r.Endpoint == LlmGatewayFactory.SecondaryEndpoint));
    }

    /// <summary>EP-01 deny-all in the shared enforcement store refuses every call, and the refusal reaches the SIEM.</summary>
    [Fact]
    public async Task DenyAll_RefusesEveryCall()
    {
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent("spn-deny");
        gateway.Registry.Register(agent, [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();
        await gateway.Services.GetRequiredService<IEnforcementStore>().SetAsync(
            new EnforcementAction(null, EnforcementLevel.Denied, "incident", "secops", DateTimeOffset.UtcNow, null), CancellationToken.None);

        var response = await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("deny_all", (await response.JsonAsync())["error"]!["code"]!.GetValue<string>());
        Assert.Empty(gateway.Models.Received);
        var audit = await gateway.AuditEventAsync(e => e.Reason == "deny_all");
        Assert.Equal(AuditDecisions.Deny, audit.Decision);
        Assert.True(await Eventually(() => gateway.Siem.Delivered.Any(e => e.EventId == audit.EventId)));
    }

    /// <summary>Embeddings route through the allowlist, have their inputs inspected (redacted) first, and are audited.</summary>
    [Fact]
    public async Task Embeddings_AreRoutedInspectedAndAudited()
    {
        using var gateway = new LlmGatewayFactory();
        var agent = LlmTestAgents.Agent("spn-embed");
        gateway.Registry.Register(agent, [LlmTestAgents.EmbedModel], Key);
        var client = gateway.CreateClient();

        var response = await client.SendAsync("/v1/embeddings", Key, new JsonObject
        {
            ["model"] = LlmGatewayFactory.EmbedModel,
            ["input"] = new JsonArray("claim C-1", "card 4111 1111 1111 1111"),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.JsonAsync();
        Assert.Equal((2, $"{LlmGatewayFactory.EmbedModel}@1"), (body["data"]!.AsArray().Count, body["model"]!.GetValue<string>()));
        var sent = Assert.Single(gateway.Models.Received).Body["input"]!.AsArray();
        Assert.Equal("card [REDACTED:pan]", sent[1]!.GetValue<string>());
        var audit = await gateway.AuditEventAsync(e => e.AgentId == agent.AgentId);
        Assert.Equal(("embeddings", 6L, null), (audit.Operation, audit.InputTokens!.Value, audit.RequestId));

        var tokenArray = await client.SendAsync("/v1/embeddings", Key, new JsonObject { ["model"] = LlmGatewayFactory.EmbedModel, ["input"] = new JsonArray(new JsonArray(1, 2)) });
        Assert.Equal(HttpStatusCode.BadRequest, tokenArray.StatusCode);
    }

    /// <summary>A registry outage fails closed for virtual keys.</summary>
    [Fact]
    public async Task RegistryOutage_FailsClosed()
    {
        using var gateway = new LlmGatewayFactory();
        gateway.Registry.Register(LlmTestAgents.Agent("spn-outage"), [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();
        gateway.Registry.Handler.Down = true;

        var response = await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("credential_unavailable", (await response.JsonAsync())["error"]!["code"]!.GetValue<string>());
        Assert.Empty(gateway.Models.Received);
    }

    /// <summary>
    /// Polls a condition.
    /// </summary>
    private static async Task<bool> Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(20);
        return condition();
    }
}
