using Testcontainers.PostgreSql;

namespace Observability.Tests.Infrastructure;

/// <summary>
/// One PostgreSQL container for the run, started on first use; each host gets its own schema.
/// </summary>
public static class Database
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Container = new(async () =>
    {
        var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await container.StartAsync();
        return container;
    });

    /// <summary>
    /// The connection string, starting the container when needed.
    /// </summary>
    /// <returns>Connection string.</returns>
    public static string ConnectionString() => Container.Value.GetAwaiter().GetResult().GetConnectionString();
}
