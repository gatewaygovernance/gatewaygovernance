using Npgsql;
using Testcontainers.PostgreSql;

namespace LlmGateway.IntegrationTests.Infrastructure;

/// <summary>
/// One PostgreSQL container for the test run, started on first use. Each gateway gets its own schema, so budget
/// counters and the ledger never leak between tests.
/// </summary>
public static class BudgetDatabase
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

    /// <summary>
    /// A fresh schema name.
    /// </summary>
    /// <returns>Schema.</returns>
    public static string NewSchema() => $"llm_{Guid.NewGuid():N}";

    /// <summary>
    /// Reads a ledger's rows for an agent.
    /// </summary>
    /// <param name="schema">Schema.</param>
    /// <param name="agentId">Agent.</param>
    /// <returns>Input tokens, output tokens and cost per row.</returns>
    public static async Task<IReadOnlyList<(long Input, long Output, decimal? Cost)>> LedgerAsync(string schema, Guid agentId)
    {
        await using var connection = new NpgsqlConnection(ConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT input_tokens, output_tokens, cost FROM {schema}.usage_ledger WHERE agent_id = @agent ORDER BY id", connection);
        command.Parameters.AddWithValue("agent", agentId);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(long, long, decimal?)>();
        while (await reader.ReadAsync()) rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetDecimal(2)));
        return rows;
    }
}
