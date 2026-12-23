using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Base class for integration tests: starts the API against a fresh database with the profiles returned by
/// <see cref="ProfileIds"/>, and hands out clients and drivers per test user.
/// </summary>
/// <param name="postgres">Shared PostgreSQL container.</param>
public abstract class RegistryTestBase(PostgresFixture postgres) : IAsyncLifetime
{
    /// <summary>The API host for this test class.</summary>
    protected RegistryApiFactory Factory { get; private set; } = null!;

    /// <summary>Connection string of this test class's database.</summary>
    protected string ConnectionString { get; private set; } = string.Empty;

    /// <summary>Compliance profiles to activate; HIPAA by default.</summary>
    protected virtual IReadOnlyList<string> ProfileIds => ["hipaa"];

    /// <summary>Extra configuration for this test class's host.</summary>
    protected virtual IReadOnlyDictionary<string, string?> ConfigurationOverrides => new Dictionary<string, string?>();

    /// <summary>The shared PostgreSQL container (for drills that work below the API).</summary>
    protected PostgresFixture Postgres => postgres;

    /// <summary>
    /// Replaces services for a test class (e.g. external sources).
    /// </summary>
    /// <param name="services">Service collection.</param>
    protected virtual void ConfigureTestServices(IServiceCollection services)
    {
    }

    /// <summary>Multi-user scenario helper bound to this host.</summary>
    protected ScenarioBuilder Scenario => new(As);

    /// <summary>
    /// Creates the database, starts the API (running migrations and profile synchronization) and seeds the person
    /// records of <see cref="TestUsers.WithPersonRecords"/>.
    /// </summary>
    /// <returns>A task completing when the API is ready.</returns>
    public async Task InitializeAsync()
    {
        ConnectionString = postgres.NewDatabaseConnectionString();
        Factory = new RegistryApiFactory(ConnectionString, ProfileIds, ConfigurationOverrides, ConfigureTestServices);
        _ = Factory.Server;
        foreach (var user in TestUsers.WithPersonRecords)
        {
            await ExecuteAsync($"""
                INSERT INTO persons ("Id", "DisplayName", "Email", "IdentityProviderId", "IdentityProviderSubject", "Active")
                VALUES ('{Guid.NewGuid()}', '{user.Subject}', '{user.Subject}@users.test', 'test', '{user.Subject}', true)
                """);
        }
    }

    /// <summary>
    /// Stops the API.
    /// </summary>
    /// <returns>A task completing when the host is disposed.</returns>
    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();

        // Each test's database has its own pool; release its idle connections now rather than after the idle timeout.
        await using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// Creates a client authenticated as <paramref name="user"/>, or anonymous when <c>null</c>.
    /// </summary>
    /// <param name="user">Caller identity.</param>
    /// <returns>The client.</returns>
    protected HttpClient ClientAs(TestUser? user)
    {
        var client = Factory.CreateClient();
        if (user is not null)
        {
            user.Authenticate(client.DefaultRequestHeaders);
        }

        return client;
    }

    /// <summary>
    /// Creates a typed API driver for <paramref name="user"/>.
    /// </summary>
    /// <param name="user">Caller identity.</param>
    /// <returns>The driver.</returns>
    protected RegistryApiDriver As(TestUser user) => new(ClientAs(user));

    /// <summary>
    /// Runs a scalar SQL query directly against the test database (for assertions the API does not expose).
    /// </summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="sql">SQL text.</param>
    /// <returns>The scalar result.</returns>
    protected Task<T> ScalarAsync<T>(string sql) =>
        RunSqlAsync(sql, async command => (T)(await command.ExecuteScalarAsync())!);

    /// <summary>
    /// Executes a SQL statement directly against the test database.
    /// </summary>
    /// <param name="sql">SQL text.</param>
    /// <returns>The number of affected rows.</returns>
    protected Task<int> ExecuteAsync(string sql) =>
        RunSqlAsync(sql, command => command.ExecuteNonQueryAsync());

    /// <summary>
    /// Opens a connection to the test database and runs one command.
    /// </summary>
    private async Task<TResult> RunSqlAsync<TResult>(string sql, Func<NpgsqlCommand, Task<TResult>> run)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await run(command);
    }
}
