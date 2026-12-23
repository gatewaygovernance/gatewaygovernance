using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Audit;
using Platform.Audit.Transports;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Audit;
using Registry.Infrastructure.AuditPipeline;
using StackExchange.Redis;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// The registry's side of the audit pipeline (plan items 4.9–4.10): the chained trail is exported once and in order;
/// gateway events are ingested (development path), queryable by agent, tool, subject, time and decision, and kept
/// append-only; and every query is itself recorded in the chained trail.
/// </summary>
/// <param name="postgres">PostgreSQL fixture.</param>
/// <param name="redis">Redis fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class AuditPipelineTests(PostgresFixture postgres, RedisFixture redis) : RegistryTestBase(postgres)
{
    private static readonly Guid AgentA = Guid.NewGuid();
    private static readonly Guid AgentB = Guid.NewGuid();
    private readonly string _stream = $"audit:test:{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> ConfigurationOverrides => new Dictionary<string, string?>
    {
        ["AuditPipeline:Export:Transport"] = "InMemory",
        ["AuditPipeline:ExportInterval"] = "00:00:00.200",
        ["AuditPipeline:Ingest:Enabled"] = "true",
        ["AuditPipeline:Ingest:RedisConnectionString"] = redis.ConnectionString,
        ["AuditPipeline:Ingest:Stream"] = _stream,
    };

    /// <summary>Registry changes reach the pipeline once each, in chain order, with ids derived from the chain hash.</summary>
    [Fact]
    public async Task RegistryChanges_AreExportedOnceInChainOrder()
    {
        var person = await As(TestUsers.Editor).CreatePersonAsync("exported@example.test");
        var transport = Factory.Services.GetRequiredKeyedService<InMemoryEventTransport>(RegistryAuditExporter.TransportName);

        Assert.True(await Eventually(() => transport.Delivered.Any(e => e.EntityId == person.Id.ToString())));
        await Factory.Services.GetRequiredService<RegistryAuditExporter>().ExportBatchAsync(CancellationToken.None);

        var delivered = transport.Delivered.ToList();
        Assert.Equal(delivered.Count, delivered.Select(e => e.ChainSequence).Distinct().Count());
        Assert.Equal(delivered.Select(e => e.ChainSequence).Order(), delivered.Select(e => e.ChainSequence));
        var change = delivered.Single(e => e.EntityId == person.Id.ToString());
        Assert.Equal((AuditEventTypes.RegistryChange, "editor-1", "created"), (change.EventType, change.ActorId, change.Reason));
        Assert.Equal(new Guid(Convert.FromHexString(change.ChainHash!)[..16]), change.EventId);
    }

    /// <summary>Ingested gateway events are queryable by agent and decision, newest first, with paging; re-deliveries are ignored.</summary>
    [Fact]
    public async Task GatewayEvents_AreIngestedAndQueryable()
    {
        var now = DateTimeOffset.UtcNow;
        var first = Event(AgentA, "claims_lookup", AuditDecisions.Allow, now.AddMinutes(-3));
        await Publish(first, Event(AgentA, "claims_lookup", AuditDecisions.Deny, now.AddMinutes(-2)), Event(AgentB, "card_lookup", AuditDecisions.Allow, now.AddMinutes(-1)), first);
        var reviewer = As(TestUsers.ComplianceReviewer);

        InvocationAuditPage? page = null;
        Assert.True(await Eventually(async () => (page = await Query(reviewer, $"agentId={AgentA}")).Events.Count == 2));

        Assert.Equal([AuditDecisions.Deny, AuditDecisions.Allow], page!.Events.Select(e => e.Decision));
        Assert.Equal(AgentB, Assert.Single((await Query(reviewer, "tool=card_lookup")).Events).AgentId);
        Assert.Single((await Query(reviewer, $"agentId={AgentA}&decision=deny")).Events);
        var firstPage = await Query(reviewer, $"agentId={AgentA}&limit=1");
        var secondPage = await Query(reviewer, $"agentId={AgentA}&limit=1&continuation={firstPage.Continuation}");
        Assert.Equal(first.EventId, Assert.Single(secondPage.Events).EventId);
        Assert.Null(secondPage.Continuation);
    }

    /// <summary>
    /// A malformed entry is dead-lettered and an over-long field clipped, and neither stalls the stream (security
    /// audit 2026-11, finding 11).
    /// </summary>
    [Fact]
    public async Task BadEvents_DoNotStallIngestion()
    {
        var agent = Guid.NewGuid();
        await using var connection = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString);
        await connection.GetDatabase().StreamAddAsync(_stream, "event", "{ not json");
        await Publish(Event(agent, new string('t', 300), AuditDecisions.Allow, DateTimeOffset.UtcNow.AddMinutes(-1)), Event(agent, "claims_lookup", AuditDecisions.Deny, DateTimeOffset.UtcNow));

        Assert.True(await Eventually(async () => (await Query(As(TestUsers.Admin), $"agentId={agent}")).Events.Count == 2));
        Assert.Equal(1, await connection.GetDatabase().StreamLengthAsync($"{_stream}:dead-letter"));
    }

    /// <summary>Only administrators and compliance reviewers may query, and every query is recorded in the chained trail.</summary>
    [Fact]
    public async Task Queries_AreRestrictedAndAudited()
    {
        var denied = await As(TestUsers.Reader).SendAsync(HttpMethod.Get, "/v1/audit/invocations");
        await Query(As(TestUsers.ComplianceReviewer), $"agentId={AgentB}");

        var trail = await As(TestUsers.Admin).SendOkAsync<List<AuditEventDto>>(HttpMethod.Get, "/v1/audit?entityType=AuditQueryRecord");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var recorded = Assert.Single(trail);
        Assert.Equal("compliance-1", recorded.ActorId);
        Assert.Contains(AgentB.ToString(), recorded.After, StringComparison.Ordinal);
    }

    /// <summary>The invocation audit table rejects UPDATE and DELETE at the database level.</summary>
    /// <param name="sql">Statement.</param>
    [Theory]
    [InlineData("""UPDATE invocation_audit SET "Decision" = 'allow'""")]
    [InlineData("DELETE FROM invocation_audit")]
    public async Task InvocationAudit_IsAppendOnly(string sql)
    {
        var auditEvent = Event(AgentA, "claims_lookup", AuditDecisions.Deny, DateTimeOffset.UtcNow);
        await Publish(auditEvent);
        Assert.True(await Eventually(async () => (await Query(As(TestUsers.Admin), $"agentId={AgentA}")).Events.Count > 0));

        var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
    }

    /// <summary>
    /// A gateway event.
    /// </summary>
    private static AuditEvent Event(Guid agentId, string tool, string decision, DateTimeOffset at) => new()
    {
        Timestamp = at,
        Source = "mcp-gateway",
        EventType = AuditEventTypes.McpRequest,
        Decision = decision,
        AgentId = agentId,
        Tool = tool,
        Method = "tools/call",
        SubjectId = "human-1",
    };

    /// <summary>
    /// Writes events to the stream the way gateways do.
    /// </summary>
    private async Task Publish(params AuditEvent[] events)
    {
        await using var connection = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString);
        foreach (var e in events) await connection.GetDatabase().StreamAddAsync(_stream, "event", JsonSerializer.Serialize(e, AuditJson.Options));
    }

    /// <summary>
    /// Runs an invocation query.
    /// </summary>
    private static Task<InvocationAuditPage> Query(RegistryApiDriver client, string filter) =>
        client.SendOkAsync<InvocationAuditPage>(HttpMethod.Get, $"/v1/audit/invocations?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"))}&{filter}");

    /// <summary>
    /// Waits for a condition (up to ten seconds).
    /// </summary>
    private static async Task<bool> Eventually(Func<bool> condition) => await Eventually(() => Task.FromResult(condition()));

    /// <summary>
    /// Waits for an asynchronous condition (up to ten seconds).
    /// </summary>
    private static async Task<bool> Eventually(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return true;
            await Task.Delay(100);
        }

        return await condition();
    }
}
