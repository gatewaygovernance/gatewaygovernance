using Npgsql;

namespace LlmGateway.Budgets;

/// <summary>
/// Budget counters and the usage ledger in PostgreSQL (<c>Integrations:Budgets: postgres</c>). A monthly spend counter
/// must survive restarts and evictions or the budget fails open, so it lives in a database, not a cache. A
/// reservation is one transaction of conditional updates (<c>used + amount &lt;= limit</c>), taken in key order so
/// concurrent calls never deadlock. The schema is created on first use, idempotently.
/// </summary>
/// <param name="dataSource">Data source.</param>
/// <param name="schema">Schema name.</param>
public sealed class PostgresBudgetStore(NpgsqlDataSource dataSource, string schema) : IBudgetStore
{
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private bool _schemaReady;

    /// <inheritdoc />
    public async Task<BudgetReservation?> ReserveAsync(IReadOnlyList<BudgetLine> lines, bool conditional, CancellationToken cancellationToken)
    {
        return await RunAsync(async (connection, transaction) =>
        {
            var before = new decimal[lines.Count];
            foreach (var (line, index) in lines.Select((l, i) => (l, i)).OrderBy(x => x.l.Key, StringComparer.Ordinal))
            {
                await using (var insert = Command(connection, transaction, $"INSERT INTO {schema}.budget_counters (budget_key, used, updated_at) VALUES (@key, 0, now()) ON CONFLICT (budget_key) DO NOTHING"))
                {
                    insert.Parameters.AddWithValue("key", line.Key);
                    await insert.ExecuteNonQueryAsync(cancellationToken);
                }

                await using var update = Command(
                    connection,
                    transaction,
                    $"UPDATE {schema}.budget_counters SET used = used + @amount, updated_at = now() WHERE budget_key = @key AND (NOT @conditional OR used + @amount <= @limit) RETURNING used - @amount");
                update.Parameters.AddWithValue("key", line.Key);
                update.Parameters.AddWithValue("amount", line.Amount);
                update.Parameters.AddWithValue("limit", line.Limit);
                update.Parameters.AddWithValue("conditional", conditional);
                if (await update.ExecuteScalarAsync(cancellationToken) is not decimal used) return null;
                before[index] = used;
            }

            return new BudgetReservation(lines, before);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BudgetBalance>> SettleAsync(BudgetReservation? reservation, IReadOnlyList<decimal> actual, UsageRecord? usage, CancellationToken cancellationToken)
    {
        return await RunAsync<IReadOnlyList<BudgetBalance>>(async (connection, transaction) =>
        {
            var balances = new List<BudgetBalance>();
            for (var i = 0; i < (reservation?.Lines.Count ?? 0); i++)
            {
                var line = reservation!.Lines[i];
                await using var update = Command(connection, transaction, $"UPDATE {schema}.budget_counters SET used = GREATEST(0, used - @reserved + @actual), updated_at = now() WHERE budget_key = @key RETURNING used");
                update.Parameters.AddWithValue("key", line.Key);
                update.Parameters.AddWithValue("reserved", line.Amount);
                update.Parameters.AddWithValue("actual", actual[i]);
                var used = await update.ExecuteScalarAsync(cancellationToken) as decimal? ?? actual[i];
                balances.Add(new BudgetBalance(line.Key, reservation.UsedBefore[i], used, line.Limit));
            }

            if (usage is not null)
            {
                await using var insert = Command(connection, transaction, $"""
                    INSERT INTO {schema}.usage_ledger
                        (occurred_at, agent_id, persona, model, model_version, binding, input_tokens, output_tokens, cached_input_tokens, cost, currency, trace_id, request_id)
                    VALUES (@at, @agent, @persona, @model, @version, @binding, @input, @output, @cached, @cost, @currency, @trace, @request)
                    """);
                insert.Parameters.AddWithValue("at", usage.OccurredAt);
                insert.Parameters.AddWithValue("agent", usage.AgentId);
                insert.Parameters.AddWithValue("persona", usage.Persona);
                insert.Parameters.AddWithValue("model", usage.Model);
                insert.Parameters.AddWithValue("version", usage.ModelVersion);
                insert.Parameters.AddWithValue("binding", (object?)usage.Binding ?? DBNull.Value);
                insert.Parameters.AddWithValue("input", usage.InputTokens);
                insert.Parameters.AddWithValue("output", usage.OutputTokens);
                insert.Parameters.AddWithValue("cached", usage.CachedInputTokens);
                insert.Parameters.AddWithValue("cost", (object?)usage.Cost ?? DBNull.Value);
                insert.Parameters.AddWithValue("currency", (object?)usage.Currency ?? DBNull.Value);
                insert.Parameters.AddWithValue("trace", usage.TraceId);
                insert.Parameters.AddWithValue("request", usage.RequestId);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            return balances;
        }, cancellationToken) ?? [];
    }

    /// <summary>
    /// Runs work in a transaction; a <c>null</c> result rolls it back. Any database failure is reported as the store
    /// being unavailable.
    /// </summary>
    private async Task<T?> RunAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T?>> work, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            await EnsureSchemaAsync(cancellationToken);
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var result = await work(connection, transaction);
            if (result is null) await transaction.RollbackAsync(cancellationToken);
            else await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            throw new BudgetStoreUnavailableException("The budget store is unavailable.", ex);
        }
    }

    /// <summary>
    /// Creates the schema, counters and ledger if they do not exist.
    /// </summary>
    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady) return;
        await _schemaGate.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady) return;
            await using var command = dataSource.CreateCommand($"""
                CREATE SCHEMA IF NOT EXISTS {schema};
                CREATE TABLE IF NOT EXISTS {schema}.budget_counters (
                    budget_key text PRIMARY KEY,
                    used numeric(20, 6) NOT NULL,
                    updated_at timestamptz NOT NULL);
                CREATE TABLE IF NOT EXISTS {schema}.usage_ledger (
                    id bigserial PRIMARY KEY,
                    occurred_at timestamptz NOT NULL,
                    agent_id uuid NOT NULL,
                    persona text NOT NULL,
                    model text NOT NULL,
                    model_version text NOT NULL,
                    binding text,
                    input_tokens bigint NOT NULL,
                    output_tokens bigint NOT NULL,
                    cached_input_tokens bigint NOT NULL,
                    cost numeric(20, 6),
                    currency text,
                    trace_id text NOT NULL,
                    request_id text NOT NULL);
                CREATE INDEX IF NOT EXISTS usage_ledger_agent_time ON {schema}.usage_ledger (agent_id, occurred_at);
                """);
            await command.ExecuteNonQueryAsync(cancellationToken);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    /// <summary>
    /// Creates a command in the transaction.
    /// </summary>
    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql) => new(sql, connection, transaction);
}
