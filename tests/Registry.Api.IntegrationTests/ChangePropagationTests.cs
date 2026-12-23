using System.Diagnostics;
using System.Text.Json;
using Platform.Messaging;
using Platform.Messaging.Transports;
using Registry.Api.IntegrationTests.Infrastructure;
using StackExchange.Redis;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Registry side of the 60-second propagation guarantee (RG-N02): an approved contract change is published through the
/// transactional outbox to the messaging transport (Redis Streams here, Service Bus in Azure) within seconds.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ChangePropagationTests(PostgresFixture postgres, RedisFixture redis) : RegistryTestBase(postgres)
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> ConfigurationOverrides => new Dictionary<string, string?>
    {
        ["Messaging:Provider"] = "Redis",
        ["Messaging:RedisConnectionString"] = redis.ConnectionString,
    };

    /// <summary>Contract approval is observed by a subscriber well inside the 60-second budget.</summary>
    [Fact]
    public async Task ContractApproval_IsPublished_WithinBudget()
    {
        var agent = await Scenario.ActiveAgentAsync("prop", "spn-prop");
        var server = await Scenario.ActiveServerAsync("claims-prop", agent.SponsorId);

        using var connection = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString);
        var transport = new RedisStreamsTransport(connection);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var approved = new TaskCompletionSource<JsonElement>();
        _ = transport.SubscribeAsync(IntegrationTopics.ContractChanged, $"test-{Guid.NewGuid():N}", (e, _) =>
        {
            var payload = JsonDocument.Parse(e.Payload).RootElement;
            if (payload.GetProperty("status").GetString() == "approved" && payload.GetProperty("agentId").GetGuid() == agent.Id)
            {
                approved.TrySetResult(payload);
            }

            return Task.CompletedTask;
        }, cts.Token);

        var stopwatch = Stopwatch.StartNew();
        await Scenario.ApprovedContractAsync(agent.Id, server.Key);
        var payload = await approved.Task.WaitAsync(cts.Token);
        stopwatch.Stop();

        Assert.Equal(1, payload.GetProperty("version").GetInt32());
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Propagation took {stopwatch.Elapsed}.");
        Assert.Equal(0L, await ScalarAsync<long>("""SELECT count(*) FROM outbox_messages WHERE "DispatchedAt" IS NULL AND "Topic" = 'contract-changed'"""));
    }
}
