using System.Net;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Messaging;

namespace Gateway.IntegrationTests;

/// <summary>
/// Policy caching with long TTLs: the registry is not called on every request, and a registry change event
/// (contract-changed) reaches the gateway and forces a refetch (RG-N02, consumer side).
/// </summary>
public sealed class PolicyCacheTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["PolicyCache:LocalTtl"] = "00:10:00",
        ["PolicyCache:RevalidateAfter"] = "00:10:00",
    };

    /// <summary>Repeated calls are served from cache; a contract-changed event invalidates it.</summary>
    [Fact]
    public async Task ContractChangedEvent_InvalidatesCachedPolicy()
    {
        var agentId = Guid.NewGuid();
        Gateway.Policies.Set(TestPolicies.ClaimsAgent("spn-cached", agentId: agentId));
        var client = Gateway.Agent("spn-cached");
        await client.InitializeAsync();
        await client.ListToolsAsync();
        await client.ListToolsAsync();
        var callsBefore = Gateway.Policies.Calls;
        Assert.Equal(1, callsBefore);

        await using var probe = new EventProbe(Gateway.Services, IntegrationTopics.ContractChanged);
        await probe.Transport.PublishAsync(
            new IntegrationEvent(Guid.NewGuid(), IntegrationTopics.ContractChanged, "ContractChanged", DateTimeOffset.UtcNow, $$"""{"agentId":"{{agentId}}","status":"revoked"}"""),
            CancellationToken.None);

        Assert.True(await EventProbe.EventuallyAsync(() =>
        {
            client.ListToolsAsync().GetAwaiter().GetResult();
            return Gateway.Policies.Calls > callsBefore;
        }));
    }
}

/// <summary>
/// Fail-closed after the hard TTL (RG-N01): once a cached policy is older than the hard TTL and the registry is still
/// down, requests are refused.
/// </summary>
public sealed class PolicyHardTtlTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["PolicyCache:HardTtl"] = "00:00:01",
    };

    /// <summary>Within the hard TTL the cached policy is served; after it the gateway fails closed.</summary>
    [Fact]
    public async Task RegistryDown_FailsClosedAfterHardTtl()
    {
        var client = await InitializedAgentAsync();
        Gateway.Policies.Down = true;

        var within = await client.ListToolsAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(1300));
        var after = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.OK, within.Status);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, after.Status);
        Assert.Equal("policy_unavailable", after.Reason);
    }
}
