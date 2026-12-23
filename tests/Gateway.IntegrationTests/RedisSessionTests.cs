using System.Net;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Gateway.IntegrationTests;

/// <summary>
/// The production session store (Redis, MG-O01): sessions survive across gateway instances and only hashed ids are stored.
/// </summary>
public sealed class RedisSessionTests : IAsyncLifetime
{
    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine").Build();
    private TestBackend _backend = null!;

    /// <summary>
    /// Starts Redis and the backend.
    /// </summary>
    /// <returns>A task completing when ready.</returns>
    public async Task InitializeAsync()
    {
        await _redis.StartAsync();
        _backend = await TestBackend.StartAsync();
    }

    /// <summary>
    /// Stops Redis and the backend.
    /// </summary>
    /// <returns>A task completing when stopped.</returns>
    public async Task DisposeAsync()
    {
        await _backend.DisposeAsync();
        await _redis.DisposeAsync();
    }

    /// <summary>A session created on one gateway replica is usable on another.</summary>
    [Fact]
    public async Task Session_IsSharedAcrossReplicas()
    {
        var settings = new Dictionary<string, string?> { ["State:Store"] = "Redis", ["State:RedisConnectionString"] = _redis.GetConnectionString() };
        await using var replicaA = new TestGatewayFactory(_backend, settings);
        await using var replicaB = new TestGatewayFactory(_backend, settings);
        ShareIdentity(replicaA, replicaB);

        var onA = replicaA.Agent("spn-claims-agent");
        await onA.InitializeAsync();
        var onB = new McpTestClient(replicaB.CreateClient(), replicaA.AgentIssuer.Token("spn-claims-agent"), replicaA.HumanIssuer.Token("h", claims: new Dictionary<string, object> { ["persona"] = TestPolicies.Persona }))
        {
            SessionId = onA.SessionId,
            ProtocolVersion = onA.ProtocolVersion,
        };

        var reply = await onB.ListToolsAsync();

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        await using var redis = await ConnectionMultiplexer.ConnectAsync(_redis.GetConnectionString());
        var keys = redis.GetServer(redis.GetEndPoints()[0]).Keys(pattern: "gw:session:*").Select(k => k.ToString()).ToList();
        Assert.Single(keys);
        Assert.DoesNotContain(onA.SessionId!, keys[0]);
    }

    /// <summary>
    /// Makes replica B trust replica A's issuers and see the same registry, so both behave like one deployment.
    /// </summary>
    private static void ShareIdentity(TestGatewayFactory a, TestGatewayFactory b)
    {
        a.Policies.Set(TestPolicies.ClaimsAgent("spn-claims-agent"));
        b.Policies.Set(TestPolicies.ClaimsAgent("spn-claims-agent"));
        _ = a.Server;
        a.AgentIssuer.Publish(b.IdpMetadata);
        a.HumanIssuer.Publish(b.IdpMetadata);
        _ = b.Server;
        a.AgentIssuer.Publish(b.IdpMetadata);
        a.HumanIssuer.Publish(b.IdpMetadata);
    }
}
