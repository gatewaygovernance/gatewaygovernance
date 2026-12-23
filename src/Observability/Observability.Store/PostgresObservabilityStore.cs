using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Observability.Core.Model;
using Observability.Core.Packs;
using Observability.Core.Replay;
using Observability.Core.Storage;

namespace Observability.Store;

/// <summary>
/// The control plane's PostgreSQL store (ADR-0023 decision 1). Writes commit spans and trace attribution together and
/// ignore a span already stored, so exporter retries are safe.
/// </summary>
public sealed partial class PostgresObservabilityStore : IObservabilityStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _data;
    private readonly string _s;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="data">Data source.</param>
    /// <param name="schema">Schema name (a lower-case identifier).</param>
    public PostgresObservabilityStore(NpgsqlDataSource data, string schema)
    {
        _data = data;
        _s = Schema.Validate(schema);
    }

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _data.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand(Schema.Ddl(_s), connection, transaction)) await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task WriteAsync(IReadOnlyList<SpanRecord> spans, CancellationToken cancellationToken)
    {
        if (spans.Count == 0) return;
        await using var connection = await _data.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var span in spans) batch.BatchCommands.Add(SpanColumns.Insert(_s, span));
        foreach (var trace in TraceSummary.From(spans)) batch.BatchCommands.Add(UpsertTrace(trace));
        await batch.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Merges a trace's attribution: a verified (platform) claim replaces an unverified one, never the reverse.
    /// </summary>
    private NpgsqlBatchCommand UpsertTrace(TraceSummary t)
    {
        static string Merge(string column) =>
            $"{column} = CASE WHEN EXCLUDED.verified AND NOT x.verified THEN COALESCE(EXCLUDED.{column}, x.{column}) ELSE COALESCE(x.{column}, EXCLUDED.{column}) END";
        var command = new NpgsqlBatchCommand($"""
            INSERT INTO {_s}.traces AS x (trace_id, agent_id, agent_key, verified, environment, persona, session_id, subject_pseudonym, started_at, ended_at, expires_at)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
            ON CONFLICT (trace_id) DO UPDATE SET
                {Merge("agent_id")}, {Merge("environment")}, {Merge("persona")}, {Merge("subject_pseudonym")},
                agent_key = COALESCE(x.agent_key, EXCLUDED.agent_key),
                session_id = COALESCE(x.session_id, EXCLUDED.session_id),
                verified = x.verified OR EXCLUDED.verified,
                started_at = LEAST(x.started_at, EXCLUDED.started_at),
                ended_at = GREATEST(x.ended_at, EXCLUDED.ended_at),
                expires_at = GREATEST(x.expires_at, EXCLUDED.expires_at)
            """);
        foreach (var value in new object?[] { t.TraceId, t.AgentId, t.AgentKey, t.Verified, t.Environment, t.Persona, t.SessionId, t.SubjectPseudonym, t.StartedAt.ToUniversalTime(), t.EndedAt.ToUniversalTime(), t.ExpiresAt.ToUniversalTime() })
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        return command;
    }

    /// <inheritdoc />
    public async Task AddFeedbackAsync(TraceFeedback feedback, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            $"INSERT INTO {_s}.feedback (id, trace_id, span_id, kind, rating, comment, author, created_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)",
            cancellationToken,
            feedback.Id, feedback.TraceId, feedback.SpanId, feedback.Kind, feedback.Rating, feedback.Comment, feedback.Author, feedback.CreatedAt.ToUniversalTime());

    /// <inheritdoc />
    public async Task<IReadOnlyList<TraceFeedback>> FeedbackAsync(Guid agentId, string? kind, DateTimeOffset since, CancellationToken cancellationToken) =>
        await QueryAsync(
            $"""
            SELECT f.id, f.trace_id, f.span_id, f.kind, f.rating, f.comment, f.author, f.created_at
            FROM {_s}.feedback f JOIN {_s}.traces t USING (trace_id)
            WHERE t.agent_id = $1 AND f.created_at >= $2 AND ($3::text IS NULL OR f.kind = $3)
            ORDER BY f.created_at DESC LIMIT 500
            """,
            ReadFeedback, cancellationToken, agentId, since.ToUniversalTime(), kind);

    /// <inheritdoc />
    public async Task<DashboardPack?> PackAsync(Guid agentId, CancellationToken cancellationToken) =>
        (await QueryAsync($"SELECT body::text FROM {_s}.packs WHERE agent_id = $1", ReadPack, cancellationToken, agentId)).FirstOrDefault();

    /// <inheritdoc />
    public async Task<IReadOnlyList<DashboardPack>> PacksAsync(CancellationToken cancellationToken) =>
        await QueryAsync($"SELECT body::text FROM {_s}.packs", ReadPack, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> SavePackAsync(DashboardPack pack, bool onlyIfMissing, CancellationToken cancellationToken)
    {
        var conflict = onlyIfMissing ? "DO NOTHING" : "DO UPDATE SET body = EXCLUDED.body";
        await using var command = _data.CreateCommand($"INSERT INTO {_s}.packs (agent_id, body) VALUES ($1, $2) ON CONFLICT (agent_id) {conflict}");
        command.Parameters.Add(new NpgsqlParameter { Value = pack.AgentId });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(pack, Json) });
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    /// <inheritdoc />
    public async Task AddScoresAsync(IReadOnlyList<OnlineScore> scores, CancellationToken cancellationToken)
    {
        if (scores.Count == 0) return;
        await using var batch = _data.CreateBatch();
        foreach (var score in scores)
        {
            var command = new NpgsqlBatchCommand(
                $"INSERT INTO {_s}.online_scores (trace_id, dimension, scorer, passed, score, scored_at) VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT DO NOTHING");
            foreach (var value in new object[] { score.TraceId, score.Dimension, score.Scorer, score.Passed, score.Score, score.ScoredAt.ToUniversalTime() })
                command.Parameters.Add(new NpgsqlParameter { Value = value });
            batch.BatchCommands.Add(command);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PurgeResult> PurgeAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var at = now.ToUniversalTime();
        var spans = await ExecuteAsync($"DELETE FROM {_s}.spans WHERE expires_at <= $1", cancellationToken, at);
        var content = await ExecuteAsync(
            $"UPDATE {_s}.spans SET content_input = NULL, content_output = NULL, content_expires_at = NULL WHERE content_expires_at <= $1", cancellationToken, at);
        var traces = await ExecuteAsync($"DELETE FROM {_s}.traces t WHERE NOT EXISTS (SELECT 1 FROM {_s}.spans s WHERE s.trace_id = t.trace_id)", cancellationToken);
        await ExecuteAsync($"DELETE FROM {_s}.feedback f WHERE NOT EXISTS (SELECT 1 FROM {_s}.traces t WHERE t.trace_id = f.trace_id)", cancellationToken);
        await ExecuteAsync($"DELETE FROM {_s}.online_scores o WHERE NOT EXISTS (SELECT 1 FROM {_s}.traces t WHERE t.trace_id = o.trace_id)", cancellationToken);
        await ExecuteAsync($"DELETE FROM {_s}.replays r WHERE NOT EXISTS (SELECT 1 FROM {_s}.traces t WHERE t.trace_id = r.trace_id)", cancellationToken);
        content += await ExecuteAsync($"UPDATE {_s}.replays SET answer = NULL, answer_expires_at = NULL WHERE answer_expires_at <= $1", cancellationToken, at);
        return new PurgeResult(spans, content, traces);
    }

    /// <inheritdoc />
    public async Task AddReplayAsync(ReplayRecord replay, string? answer, DateTimeOffset answerExpiresAt, CancellationToken cancellationToken)
    {
        await using var command = _data.CreateCommand($"INSERT INTO {_s}.replays (id, trace_id, body, answer, answer_expires_at, created_at) VALUES ($1, $2, $3, $4, $5, $6)");
        command.Parameters.Add(new NpgsqlParameter { Value = replay.Id });
        command.Parameters.Add(new NpgsqlParameter { Value = replay.TraceId });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(replay, Json) });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)answer ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = answer is null ? DBNull.Value : answerExpiresAt.ToUniversalTime() });
        command.Parameters.Add(new NpgsqlParameter { Value = replay.CreatedAt.ToUniversalTime() });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ReplayRecord?> ReplayAsync(Guid replayId, CancellationToken cancellationToken) =>
        (await QueryAsync($"SELECT body FROM {_s}.replays WHERE id = $1", ReadReplay, cancellationToken, replayId)).FirstOrDefault();

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReplayRecord>> ReplaysAsync(string traceId, CancellationToken cancellationToken) =>
        await QueryAsync($"SELECT body FROM {_s}.replays WHERE trace_id = $1 ORDER BY created_at DESC", ReadReplay, cancellationToken, traceId);

    /// <inheritdoc />
    public async Task<string?> ReplayAnswerAsync(Guid replayId, CancellationToken cancellationToken) =>
        (await QueryAsync($"SELECT answer FROM {_s}.replays WHERE id = $1 AND answer_expires_at > now()", r => r.IsDBNull(0) ? null : r.GetString(0), cancellationToken, replayId))
        .FirstOrDefault();

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentStorage>> StorageAsync(CancellationToken cancellationToken) =>
        await QueryAsync(
            $"SELECT t.agent_id, count(*), COALESCE(sum(pg_column_size(s.*)), 0)::bigint FROM {_s}.spans s LEFT JOIN {_s}.traces t USING (trace_id) GROUP BY t.agent_id",
            r => new AgentStorage(r.IsDBNull(0) ? null : r.GetGuid(0), r.GetInt64(1), r.GetInt64(2)),
            cancellationToken);

    /// <summary>
    /// Runs a statement with positional parameters.
    /// </summary>
    private async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params object?[] values)
    {
        await using var command = Command(sql, values);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Runs a query with positional parameters and maps each row.
    /// </summary>
    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken cancellationToken, params object?[] values)
    {
        await using var command = Command(sql, values);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken)) rows.Add(map(reader));
        return rows;
    }

    /// <summary>
    /// A command with positional parameters; a <c>null</c> is sent as an untyped SQL NULL, so SQL that compares one casts it.
    /// </summary>
    private NpgsqlCommand Command(string sql, object?[] values)
    {
        var command = _data.CreateCommand(sql);
        foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        return command;
    }

    private static TraceFeedback ReadFeedback(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt32(4),
        r.IsDBNull(5) ? null : r.GetString(5), r.GetString(6), r.GetFieldValue<DateTimeOffset>(7));

    private static DashboardPack ReadPack(NpgsqlDataReader r) => JsonSerializer.Deserialize<DashboardPack>(r.GetString(0), Json)!;

    private static ReplayRecord ReadReplay(NpgsqlDataReader r) => JsonSerializer.Deserialize<ReplayRecord>(r.GetString(0), Json)!;
}
