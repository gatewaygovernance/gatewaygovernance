using Npgsql;
using Testcontainers.PostgreSql;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// One PostgreSQL container shared by all integration tests. Each test class gets its own database so tests are
/// isolated without paying container start-up per class.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Every test gets its own database (and connection pool), so the server needs more than the default 100 slots.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=500").Build();

    /// <summary>
    /// Starts the container.
    /// </summary>
    /// <returns>A task completing when PostgreSQL accepts connections.</returns>
    public Task InitializeAsync() => _container.StartAsync();

    /// <summary>
    /// Stops and removes the container.
    /// </summary>
    /// <returns>A task completing when the container is gone.</returns>
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>
    /// Runs a command inside the database container (backup and restore drills).
    /// </summary>
    /// <param name="command">Command and arguments.</param>
    /// <returns>Exit code and output.</returns>
    public async Task<(long ExitCode, string Output)> ExecAsync(params string[] command)
    {
        var result = await _container.ExecAsync(command);
        return (result.ExitCode ?? -1, result.Stdout + result.Stderr);
    }

    /// <summary>
    /// Returns the database name of a connection string.
    /// </summary>
    /// <param name="connectionString">Connection string.</param>
    /// <returns>Database name.</returns>
    public static string DatabaseOf(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString).Database!;

    /// <summary>
    /// Returns a connection string for a fresh, uniquely named database (created by the API's migrations on start).
    /// </summary>
    /// <returns>The connection string.</returns>
    public string NewDatabaseConnectionString() =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = $"registry_{Guid.NewGuid():N}" }.ConnectionString;
}

/// <summary>
/// xUnit collection that shares the PostgreSQL and Redis containers across test classes.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>, ICollectionFixture<RedisFixture>
{
    /// <summary>Collection name used by test classes.</summary>
    public const string Name = "postgres";
}
