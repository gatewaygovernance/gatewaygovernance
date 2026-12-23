using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Testcontainers.Redis;

namespace Gateway.IntegrationTests;

/// <summary>
/// Production state on Redis across two replicas: an EP-01 deny set on one replica applies on the other, and rate
/// counters are shared (no per-pod overshoot).
/// </summary>
public sealed class RedisFleetTests : IAsyncLifetime
{
    private static readonly Guid AgentId = Guid.Parse("99999999-8888-7777-6666-555555555555");
    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine").Build();
    private TestBackend _backend = null!;
    private TestGatewayFactory _a = null!;
    private TestGatewayFactory _b = null!;

    /// <summary>
    /// Starts Redis, the backend and two gateway replicas that trust the same issuers.
    /// </summary>
    /// <returns>A task completing when ready.</returns>
    public async Task InitializeAsync()
    {
        await _redis.StartAsync();
        _backend = await TestBackend.StartAsync();
        var settings = new Dictionary<string, string?>
        {
            ["State:Store"] = "Redis",
            ["State:RedisConnectionString"] = _redis.GetConnectionString(),
            ["RateLimiting:AutoSuspendAfterBreaches"] = "0",
        };
        _a = new TestGatewayFactory(_backend, settings);
        _b = new TestGatewayFactory(_backend, settings);
        foreach (var replica in new[] { _a, _b })
        {
            replica.Policies.Set(TestPolicies.ClaimsAgent("spn-fleet", agentId: AgentId, toolCallsPerMinute: 3));
            _ = replica.Server;
            _a.AgentIssuer.Publish(replica.IdpMetadata);
            _a.HumanIssuer.Publish(replica.IdpMetadata);
            _a.AdminIssuer.Publish(replica.IdpMetadata);
        }
    }

    /// <summary>
    /// Stops everything.
    /// </summary>
    /// <returns>A task completing when stopped.</returns>
    public async Task DisposeAsync()
    {
        await _a.DisposeAsync();
        await _b.DisposeAsync();
        await _backend.DisposeAsync();
        await _redis.DisposeAsync();
    }

    /// <summary>A deny set through replica A refuses the agent on replica B within the store's one-second refresh bound.</summary>
    [Fact]
    public async Task Deny_OnOneReplica_AppliesOnAnother()
    {
        var onB = await ClientAsync(_b);

        var response = await _a.Admin().PutAsJsonAsync($"/admin/v1/enforcement/agents/{AgentId}", new { level = "Denied", reason = "Fleet test" });
        var started = DateTime.UtcNow;
        var reply = await onB.ListToolsAsync();
        while (reply.Reason != "agent_denied" && DateTime.UtcNow - started < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(100);
            reply = await onB.ListToolsAsync();
        }

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("agent_denied", reply.Reason);
    }

    /// <summary>Rate counters are shared: 3/min means 3 calls across both replicas.</summary>
    [Fact]
    public async Task RateCeiling_IsSharedAcrossReplicas()
    {
        var onA = await ClientAsync(_a);
        var onB = await ClientAsync(_b);

        var statuses = new List<HttpStatusCode>();
        foreach (var client in new[] { onA, onB, onA, onB })
        {
            statuses.Add((await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" })).Status);
        }

        Assert.Equal(3, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[3]);
    }

    /// <summary>
    /// Initializes a client on a replica using replica A's issuers.
    /// </summary>
    private async Task<McpTestClient> ClientAsync(TestGatewayFactory replica)
    {
        var client = new McpTestClient(
            replica.CreateClient(),
            _a.AgentIssuer.Token("spn-fleet"),
            _a.HumanIssuer.Token("h", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona }));
        await client.InitializeAsync();
        return client;
    }
}
