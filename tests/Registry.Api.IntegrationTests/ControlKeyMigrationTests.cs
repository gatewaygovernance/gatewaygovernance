using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// The ADR-0029 migration converts stored control exceptions to the current keys, and back.
/// </summary>
/// <param name="postgres">Shared PostgreSQL container.</param>
[Collection(PostgresCollection.Name)]
public sealed class ControlKeyMigrationTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    private const string Before = "20261108140000_AgentPrincipalUniqueness";

    /// <summary>Every former id is converted; a merged control returns to the id its component used.</summary>
    [Fact]
    public async Task Exceptions_AreConvertedBothWays()
    {
        (string Component, string Former, string Key)[] rows =
        [
            ("mcp-gateway", "MG-02", "contract-authorization"), ("llm-gateway", "LG-06", "contract-authorization"),
            ("mcp-gateway", "MG-05", "rate-limits"), ("llm-gateway", "PL-03", "rate-limits"),
            ("registry", "MG-F08", "manifest-signature"), ("registry", "LC-04", "directory-reconciliation"),
        ];
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistryDbContext>();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(Before);
        foreach (var (component, former, _) in rows)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO control_exceptions ("Id", "Reference", "Component", "ControlId", "Reason", "ExpiresOn", "RequestedBy", "RequestedAt", "Status", "UpdatedAt")
                VALUES ({Guid.NewGuid()}, {"EXC-" + former}, {component}, {former}, 'test', '2027-01-31', 'requester', now(), 'Approved', now())
                """);
        }

        await migrator.MigrateAsync();
        Assert.Equal(rows.ToDictionary(r => "EXC-" + r.Former, r => r.Key), await StoredAsync(db));

        await migrator.MigrateAsync(Before);
        Assert.Equal(rows.ToDictionary(r => "EXC-" + r.Former, r => r.Former), await StoredAsync(db));
        await migrator.MigrateAsync();
    }

    /// <summary>
    /// Reads the stored control ids by reference.
    /// </summary>
    private static Task<Dictionary<string, string>> StoredAsync(RegistryDbContext db) =>
        db.ControlExceptions.AsNoTracking().ToDictionaryAsync(e => e.Reference, e => e.ControlId);
}
