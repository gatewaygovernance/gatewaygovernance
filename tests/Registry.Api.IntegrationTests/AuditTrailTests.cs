using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Registry.Infrastructure.Operations;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Audit;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Immutable, attributable audit trail (registry-audit-trail, registry-audit-retention): database-enforced append-only and hash-chain verification.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AuditTrailTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>UPDATE, DELETE and TRUNCATE on the audit table are rejected by the database itself.</summary>
    [Theory]
    [InlineData("""UPDATE audit_events SET "ActorId" = 'tampered'""")]
    [InlineData("DELETE FROM audit_events")]
    [InlineData("TRUNCATE audit_events")]
    public async Task AuditTable_RejectsMutation(string sql)
    {
        await As(TestUsers.Editor).CreatePersonAsync("audited@example.test");

        var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
    }

    /// <summary>Operational gauges read real data (expiring agreements, unexported trail entries).</summary>
    [Fact]
    public async Task Gauges_ReflectRegistryState()
    {
        await As(TestUsers.Editor).CreateVendorAsync("Expiring Vendor", "baa");

        var snapshot = await Factory.Services.GetRequiredService<RegistryGauges>().RefreshAsync(CancellationToken.None);

        Assert.True(snapshot.AuditExportLag >= 1);
        Assert.Equal(0, snapshot.BreakGlassActive);
    }

    /// <summary>Every change is attributed to the caller and the hash chain verifies end to end.</summary>
    [Fact]
    public async Task Changes_AreAttributedAndChainVerifies()
    {
        var editor = As(TestUsers.Editor);
        await editor.CreatePersonAsync("first@example.test");
        await editor.CreateThemeAsync("Theme A");
        await editor.CreateVendorAsync("Vendor A", "baa");

        var admin = As(TestUsers.Admin);
        var events = await admin.SendOkAsync<List<AuditEventDto>>(HttpMethod.Get, "/v1/audit?entityType=Person");
        var personCreated = Assert.Single(events);
        Assert.Equal(TestUsers.Editor.Subject, personCreated.ActorId);
        Assert.Null(personCreated.Before);

        var verification = await admin.SendOkAsync<AuditVerificationResult>(HttpMethod.Get, "/v1/audit/verify");
        Assert.True(verification.Intact);
        Assert.True(verification.EventsVerified >= 4);
    }

    /// <summary>Updating an entity records the previous snapshot as "before".</summary>
    [Fact]
    public async Task Update_RecordsBeforeAndAfter()
    {
        var editor = As(TestUsers.Editor);
        var person = await editor.CreatePersonAsync("before-after@example.test");
        await editor.SendOkAsync<object>(HttpMethod.Put, $"/v1/persons/{person.Id}", new Contracts.People.PersonRequest("Renamed", person.Email, null, null));

        var events = await As(TestUsers.Admin).SendOkAsync<List<AuditEventDto>>(HttpMethod.Get, $"/v1/audit?entityId={person.Id}");

        var update = events.First(e => e.Action == "updated");
        Assert.Contains(person.DisplayName, update.Before);
        Assert.Contains("Renamed", update.After);
    }

    /// <summary>Only administrators can read the audit trail.</summary>
    [Fact]
    public async Task Audit_RequiresAdmin()
    {
        var response = await As(TestUsers.Editor).SendAsync(HttpMethod.Get, "/v1/audit");

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, response.StatusCode);
    }
}
