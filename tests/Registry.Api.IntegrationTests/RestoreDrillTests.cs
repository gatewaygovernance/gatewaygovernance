using Npgsql;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Audit;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Backup and restore drill (plan item 6.9, RG-O02): a logical backup of a populated registry restored into a new
/// database serves the same data, its audit hash chain verifies end to end, append-only protection is restored with it,
/// and the restored registry keeps extending the chain. The production procedure (PITR on Flexible Server) is in
/// docs/runbooks/disaster-recovery.md and ends with the same verification.
/// </summary>
/// <param name="postgres">PostgreSQL fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class RestoreDrillTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>Backup, restore, verify the chain, confirm immutability, continue.</summary>
    [Fact]
    public async Task Restore_PreservesVerifiedChainAndImmutability()
    {
        await Scenario.ActiveAgentAsync("drill", "sp-drill");
        var before = await As(TestUsers.Admin).SendOkAsync<AuditVerificationResult>(HttpMethod.Get, "/v1/audit/verify");
        var source = PostgresFixture.DatabaseOf(ConnectionString);
        var restoredConnection = Postgres.NewDatabaseConnectionString();
        var target = PostgresFixture.DatabaseOf(restoredConnection);

        await Run("pg_dump", "-U", "postgres", "-d", source, "-Fc", "-f", $"/tmp/{source}.dump");
        await Run("createdb", "-U", "postgres", target);
        await Run("pg_restore", "-U", "postgres", "-d", target, "--exit-on-error", $"/tmp/{source}.dump");

        await using var restored = new RegistryApiFactory(restoredConnection, ProfileIds);
        var admin = new RegistryApiDriver(ClientFor(restored, TestUsers.Admin));
        var after = await admin.SendOkAsync<AuditVerificationResult>(HttpMethod.Get, "/v1/audit/verify");
        var mutation = await Record.ExceptionAsync(() => Execute(restoredConnection, """UPDATE audit_events SET "ActorId" = 'tampered'"""));
        await new RegistryApiDriver(ClientFor(restored, TestUsers.Editor)).CreatePersonAsync("after-restore@example.test");
        var extended = await admin.SendOkAsync<AuditVerificationResult>(HttpMethod.Get, "/v1/audit/verify");

        Assert.True(before.Intact && after.Intact && extended.Intact);
        // The restored instance records its effective controls on the chain at startup (ADR-0011): one event more.
        Assert.Equal(before.EventsVerified + 1, after.EventsVerified);
        Assert.True(extended.EventsVerified > after.EventsVerified);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(mutation).SqlState);
    }

    /// <summary>
    /// Runs a command in the database container and requires success.
    /// </summary>
    private async Task Run(params string[] command)
    {
        var (exitCode, output) = await Postgres.ExecAsync(command);
        Assert.True(exitCode == 0, $"{string.Join(' ', command)} failed: {output}");
    }

    /// <summary>
    /// A client for another API instance acting as a test user.
    /// </summary>
    private static HttpClient ClientFor(RegistryApiFactory factory, TestUser user)
    {
        var client = factory.CreateClient();
        user.Authenticate(client.DefaultRequestHeaders);
        return client;
    }

    /// <summary>
    /// Runs SQL against a database.
    /// </summary>
    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
