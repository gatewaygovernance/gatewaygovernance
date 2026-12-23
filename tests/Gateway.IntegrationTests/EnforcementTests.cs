using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Messaging;

namespace Gateway.IntegrationTests;

/// <summary>
/// Graduated enforcement through the admin plane (agent-enforcement-levels, EP-01, admin-mfa): deny, suspend, throttle and global deny-all,
/// effective on the next call; admin access requires the admin port, role and MFA.
/// </summary>
public sealed class EnforcementTests : GatewayTestBase
{
    private static readonly Guid AgentId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:AutoSuspendAfterBreaches"] = "0",
    };

    /// <summary>Denying an agent refuses its next call; restoring re-enables it; the change is published.</summary>
    [Fact]
    public async Task DenyAgent_TakesEffectOnNextCall()
    {
        var client = await ActiveAgentAsync();
        await using var probe = new EventProbe(Gateway.Services, IntegrationTopics.EnforcementChanged);
        var admin = Gateway.Admin();

        var denied = await admin.PutAsJsonAsync($"/admin/v1/enforcement/agents/{AgentId}", new { level = "Denied", reason = "Incident 42" });
        var refused = await client.ListToolsAsync();
        var restored = await admin.DeleteAsync($"/admin/v1/enforcement/agents/{AgentId}");
        var allowed = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Equal("agent_denied", refused.Reason);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.Status);
        Assert.True(await EventProbe.EventuallyAsync(() => probe.Events.Count >= 2));
        Assert.Contains("admin-1", probe.Events.First().Payload);
    }

    /// <summary>A suspension with an expiry lapses on its own.</summary>
    [Fact]
    public async Task Suspension_ExpiresAutomatically()
    {
        var client = await ActiveAgentAsync();
        await Gateway.Admin().PutAsJsonAsync($"/admin/v1/enforcement/agents/{AgentId}", new { level = "Suspended", reason = "Review", expiresAt = DateTimeOffset.UtcNow.AddSeconds(1) });

        var during = await client.ListToolsAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(1300));
        var after = await client.ListToolsAsync();

        Assert.Equal("agent_suspended", during.Reason);
        Assert.Equal(HttpStatusCode.OK, after.Status);
    }

    /// <summary>Global deny-all refuses every agent.</summary>
    [Fact]
    public async Task DenyAll_RefusesEveryAgent()
    {
        var client = await ActiveAgentAsync();

        await Gateway.Admin().PutAsJsonAsync("/admin/v1/enforcement/global", new { denyAll = true, reason = "Major incident" });
        var reply = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        Assert.Equal("deny_all", reply.Reason);
    }

    /// <summary>Throttling shrinks rate ceilings (30/min x 0.1 = 3/min).</summary>
    [Fact]
    public async Task Throttle_ReducesCeilings()
    {
        var client = await ActiveAgentAsync();
        await Gateway.Admin().PutAsJsonAsync($"/admin/v1/enforcement/agents/{AgentId}", new { level = "Throttled", reason = "Noisy" });

        var replies = new List<McpReply>();
        for (var i = 0; i < 4; i++) replies.Add(await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = $"C{i}" }));

        Assert.All(replies.Take(3), r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Equal(HttpStatusCode.TooManyRequests, replies[3].Status);
    }

    /// <summary>The reconciliation job's app identity may read enforcement state but never change it; a user token with the same role may not.</summary>
    [Fact]
    public async Task ReconcilerRole_IsReadOnlyAndAppOnly()
    {
        var reconciler = Gateway.Admin(roles: ["Gateway.Reconciler"], mfa: false);
        var delegated = Gateway.Listener(TestGatewayFactory.AdminPort);
        delegated.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            Gateway.AdminIssuer.Token("user-1", TestGatewayFactory.AdminAudience, new Dictionary<string, object> { ["roles"] = new[] { "Gateway.Reconciler" }, ["scp"] = "admin.read" }));

        var read = await reconciler.GetAsync("/admin/v1/enforcement");
        var change = await reconciler.PutAsJsonAsync($"/admin/v1/enforcement/agents/{AgentId}", new { level = "Denied", reason = "should fail" });
        var userRead = await delegated.GetAsync("/admin/v1/enforcement");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, userRead.StatusCode);
    }

    /// <summary>
    /// The admin plane requires the admin role and MFA, and does not answer on the data-plane port, even to a request
    /// whose Host header names the admin port.
    /// </summary>
    [Fact]
    public async Task AdminPlane_IsProtected()
    {
        var withoutMfa = await Gateway.Admin(mfa: false).GetAsync("/admin/v1/enforcement");
        var withoutRole = await Gateway.Admin(roles: ["Registry.Reader"]).GetAsync("/admin/v1/enforcement");
        var anonymous = await Gateway.Listener(TestGatewayFactory.AdminPort).GetAsync("/admin/v1/enforcement");
        var dataPlane = Gateway.Listener(TestGatewayFactory.DataPlanePort);
        dataPlane.DefaultRequestHeaders.Authorization = Gateway.Admin().DefaultRequestHeaders.Authorization;
        var wrongPort = await dataPlane.GetAsync("/admin/v1/enforcement");
        var spoofed = Gateway.Listener(TestGatewayFactory.DataPlanePort, $"x:{TestGatewayFactory.AdminPort}");
        spoofed.DefaultRequestHeaders.Authorization = dataPlane.DefaultRequestHeaders.Authorization;
        var spoofedRead = await spoofed.GetAsync("/admin/v1/enforcement");
        var spoofedChange = await spoofed.PutAsJsonAsync("/admin/v1/enforcement/global", new { denyAll = true, reason = "spoofed" });
        var ok = await Gateway.Admin().GetAsync("/admin/v1/enforcement");

        Assert.Equal(HttpStatusCode.Forbidden, withoutMfa.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withoutRole.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongPort.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (spoofedRead.StatusCode, spoofedChange.StatusCode));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    /// <summary>
    /// Registers an agent with the fixed id and returns an initialized client.
    /// </summary>
    private async Task<McpTestClient> ActiveAgentAsync()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-enforced", agentId: AgentId));
        var client = Gateway.Agent("spn-enforced");
        await client.InitializeAsync();
        return client;
    }
}
