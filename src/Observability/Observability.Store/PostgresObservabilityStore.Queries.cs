using System.Text;
using Npgsql;
using Observability.Core.Analytics;
using Observability.Core.Model;

namespace Observability.Store;

/// <summary>
/// Read paths: trace views, search, signals, drift profiles, cost and roll-up totals.
/// </summary>
public sealed partial class PostgresObservabilityStore
{
    private const string TraceColumns = "trace_id, agent_id, agent_key, verified, environment, persona, session_id, subject_pseudonym, started_at, ended_at, expires_at";

    /// <inheritdoc />
    public async Task<TraceDetail?> TraceAsync(string traceId, CancellationToken cancellationToken)
    {
        var summary = (await QueryAsync($"SELECT {TraceColumns} FROM {_s}.traces WHERE trace_id = $1", ReadTrace, cancellationToken, traceId)).FirstOrDefault();
        if (summary is null) return null;
        var spans = await QueryAsync($"SELECT {SpanColumns.Readable} FROM {_s}.spans WHERE trace_id = $1 ORDER BY start_time", SpanColumns.Read, cancellationToken, traceId);
        var feedback = await QueryAsync(
            $"SELECT id, trace_id, span_id, kind, rating, comment, author, created_at FROM {_s}.feedback WHERE trace_id = $1 ORDER BY created_at", ReadFeedback, cancellationToken, traceId);
        var scores = await QueryAsync(
            $"SELECT trace_id, dimension, scorer, passed, score, scored_at FROM {_s}.online_scores WHERE trace_id = $1",
            r => new OnlineScore(r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetDouble(4), r.GetFieldValue<DateTimeOffset>(5)),
            cancellationToken, traceId);
        return new TraceDetail(summary, spans, feedback, scores, TraceDetail.FindAgentHandoffs(spans));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SpanContentView>> ContentAsync(string traceId, CancellationToken cancellationToken) =>
        await QueryAsync(
            $"""
            SELECT span_id, name, content_input, content_output FROM {_s}.spans
            WHERE trace_id = $1 AND (content_input IS NOT NULL OR content_output IS NOT NULL) AND content_expires_at > now()
            ORDER BY start_time
            """,
            r => new SpanContentView(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)),
            cancellationToken, traceId);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TraceSummary>> SearchAsync(TraceFilter filter, CancellationToken cancellationToken)
    {
        var sql = new StringBuilder($"SELECT {TraceColumns} FROM {_s}.traces t WHERE true");
        var values = new List<object?>();
        string Next(object value)
        {
            values.Add(value);
            return $"${values.Count}";
        }

        void Trace(string column, object? value)
        {
            if (value is not null) sql.Append($" AND t.{column} = {Next(value)}");
        }

        void Span(string condition, object? value)
        {
            if (value is not null) sql.Append($" AND EXISTS (SELECT 1 FROM {_s}.spans s WHERE s.trace_id = t.trace_id AND {string.Format(condition, Next(value))})");
        }

        if (filter.Scope is { } scope) sql.Append($" AND t.agent_id = ANY({Next(scope.ToArray())})");
        Trace("agent_id", filter.AgentId);
        Trace("persona", filter.Persona);
        Trace("session_id", filter.SessionId);
        Trace("subject_pseudonym", filter.Subject);
        Trace("environment", filter.Environment);
        if (filter.From is { } from) sql.Append($" AND t.started_at >= {Next(from.ToUniversalTime())}");
        if (filter.To is { } to) sql.Append($" AND t.started_at < {Next(to.ToUniversalTime())}");
        Span("{0} IN (s.model, s.model_version, s.response_model)", filter.Model);
        Span("s.prompt_version = {0}", filter.PromptVersion);
        Span("s.tool = {0}", filter.Tool);
        Span("s.server = {0}", filter.Server);
        Span("s.kind = {0}", filter.Kind);
        Span("s.decision = {0}", filter.Decision);
        Span("s.reason = {0}", filter.Reason);
        Span("s.outcome_class = {0}", filter.OutcomeClass);
        Span("s.inspection_outcome = {0}", filter.Inspection);
        if (filter.AttributeKey is { } key && filter.AttributeValue is { } value) Span($"s.attributes ->> {Next(key)} = {{0}}", value);
        if (filter.Error is { } error) sql.Append($" AND {(error ? string.Empty : "NOT ")}EXISTS (SELECT 1 FROM {_s}.spans s WHERE s.trace_id = t.trace_id AND s.is_error)");
        sql.Append($" ORDER BY t.started_at DESC LIMIT {Math.Clamp(filter.Limit, 1, 500)}");
        return await QueryAsync(sql.ToString(), ReadTrace, cancellationToken, [.. values]);
    }

    /// <inheritdoc />
    public async Task<SignalCounts> SignalsAsync(Guid agentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        (await QueryAsync(
            $"""
            WITH tr AS (
                SELECT trace_id, EXTRACT(EPOCH FROM (ended_at - started_at)) * 1000 AS ms FROM {_s}.traces
                WHERE agent_id = $1 AND verified AND started_at >= $2 AND started_at < $3),
            sp AS (SELECT s.* FROM {_s}.spans s JOIN tr USING (trace_id))
            SELECT
                (SELECT count(*) FROM tr),
                (SELECT count(DISTINCT trace_id) FROM sp WHERE is_error),
                (SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY ms) FROM tr),
                (SELECT percentile_cont(0.95) WITHIN GROUP (ORDER BY ms) FROM tr),
                (SELECT percentile_cont(0.99) WITHIN GROUP (ORDER BY ms) FROM tr),
                count(*),
                count(*) FILTER (WHERE kind = 'llm' AND trust = 'platform'),
                count(*) FILTER (WHERE kind = 'tool' AND trust = 'platform'),
                count(*) FILTER (WHERE kind = 'tool' AND trust = 'platform' AND (is_error OR (decision IS NOT NULL AND decision <> 'allow'))),
                count(*) FILTER (WHERE inspection_outcome IS NOT NULL AND trust = 'platform'),
                count(*) FILTER (WHERE guardrail_block AND trust = 'platform'),
                count(*) FILTER (WHERE kind = 'llm' AND trust = 'platform' AND fallback),
                count(*) FILTER (WHERE kind = 'llm' AND trust = 'platform' AND cache_hit),
                count(*) FILTER (WHERE outcome_class = 'rate_limit' AND trust = 'platform'),
                count(DISTINCT trace_id) FILTER (WHERE kind = 'human_handoff'),
                COALESCE(sum(input_tokens) FILTER (WHERE trust = 'platform'), 0)::bigint,
                COALESCE(sum(output_tokens) FILTER (WHERE trust = 'platform'), 0)::bigint,
                COALESCE(sum(cost) FILTER (WHERE trust = 'platform'), 0)
            FROM sp
            """,
            r => new SignalCounts(
                r.GetInt64(0), r.GetInt64(1), Double(r, 2), Double(r, 3), Double(r, 4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8),
                r.GetInt64(9), r.GetInt64(10), r.GetInt64(11), r.GetInt64(12), r.GetInt64(13), r.GetInt64(14), r.GetInt64(15), r.GetInt64(16), r.GetDecimal(17)),
            cancellationToken, agentId, from.ToUniversalTime(), to.ToUniversalTime()))[0];

    /// <inheritdoc />
    public async Task<WindowProfile> ProfileAsync(Guid agentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var window = $"""
            WITH tr AS (SELECT trace_id FROM {_s}.traces WHERE agent_id = $1 AND verified AND started_at >= $2 AND started_at < $3),
            sp AS (SELECT s.* FROM {_s}.spans s JOIN tr USING (trace_id))
            """;
        object[] args = [agentId, from.ToUniversalTime(), to.ToUniversalTime()];
        var tools = await CountsAsync($"{window} SELECT tool, count(*) FROM sp WHERE kind = 'tool' AND trust = 'platform' AND tool IS NOT NULL GROUP BY tool", args, cancellationToken);
        var finishes = await CountsAsync(
            $"""
            {window}
            SELECT key, count(*) FROM (
                SELECT 'finish:' || COALESCE(finish_reason, 'none') AS key FROM sp WHERE kind = 'llm' AND trust = 'platform'
                UNION ALL
                SELECT 'turn:' || (attributes ->> 'agent.turn.status') FROM sp WHERE kind = 'agent' AND attributes ? 'agent.turn.status') k
            GROUP BY key
            """,
            args, cancellationToken);
        var models = await QueryAsync(
            $"""
            {window}
            SELECT 'response:' || response_model FROM sp WHERE kind = 'llm' AND trust = 'platform' AND response_model IS NOT NULL
            UNION SELECT 'version:' || model_version FROM sp WHERE kind = 'llm' AND trust = 'platform' AND model_version IS NOT NULL
            """,
            r => r.GetString(0), cancellationToken, args);
        return (await QueryAsync(
            $"""
            {window}
            SELECT
                (SELECT avg(output_tokens)::double precision FROM sp WHERE kind = 'llm' AND trust = 'platform' AND output_tokens IS NOT NULL),
                (SELECT count(*) FROM sp WHERE inspection_outcome IS NOT NULL AND trust = 'platform'),
                (SELECT count(*) FROM sp WHERE guardrail_block AND trust = 'platform'),
                (SELECT avg(CASE WHEN o.passed THEN 1.0 ELSE 0.0 END)::double precision FROM {_s}.online_scores o JOIN tr USING (trace_id)),
                (SELECT count(*) FROM {_s}.online_scores o JOIN tr USING (trace_id))
            """,
            r => new WindowProfile(tools, finishes, Double(r, 0), r.GetInt64(1), r.GetInt64(2), models.ToHashSet(StringComparer.Ordinal), Double(r, 3), r.GetInt64(4)),
            cancellationToken, args))[0];
    }

    /// <inheritdoc />
    public async Task<CostData> CostAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var spend = $"""
            WITH c AS (
                SELECT s.trace_id, s.start_time, s.model, s.cost, t.persona FROM {_s}.spans s JOIN {_s}.traces t USING (trace_id)
                WHERE t.agent_id = $1 AND s.trust = 'platform' AND s.cost IS NOT NULL AND s.start_time >= $2 AND s.start_time < $3)
            """;
        object[] month = [agentId, CostReport.MonthStart(now).ToUniversalTime(), now.ToUniversalTime()];
        object[] week = [agentId, now.AddDays(-7).ToUniversalTime(), now.ToUniversalTime()];
        var mtd = (await QueryAsync($"{spend} SELECT COALESCE(sum(cost), 0) FROM c", r => r.GetDecimal(0), cancellationToken, month))[0];
        var lastWeek = (await QueryAsync($"{spend} SELECT COALESCE(sum(cost), 0) FROM c", r => r.GetDecimal(0), cancellationToken, week))[0];
        var byPersona = await SumsAsync($"{spend} SELECT COALESCE(persona, '(none)'), sum(cost) FROM c GROUP BY 1", month, cancellationToken);
        var byModel = await SumsAsync($"{spend} SELECT COALESCE(model, '(none)'), sum(cost) FROM c GROUP BY 1", month, cancellationToken);
        var byTool = await SumsAsync(
            $"""
            {spend},
            per AS (SELECT trace_id, sum(cost) AS cost FROM c GROUP BY trace_id),
            tools AS (SELECT DISTINCT s.trace_id, s.tool FROM {_s}.spans s JOIN per USING (trace_id) WHERE s.kind = 'tool' AND s.trust = 'platform' AND s.tool IS NOT NULL),
            n AS (SELECT trace_id, count(*) AS c FROM tools GROUP BY trace_id)
            SELECT COALESCE(tools.tool, '(none)'), sum(per.cost / COALESCE(n.c, 1))
            FROM per LEFT JOIN tools USING (trace_id) LEFT JOIN n USING (trace_id) GROUP BY 1
            """,
            month, cancellationToken);
        return new CostData(mtd, lastWeek, byPersona, byModel, byTool);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentTotals>> TotalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        await QueryAsync(
            $"""
            SELECT t.agent_id, count(DISTINCT t.trace_id), count(DISTINCT t.trace_id) FILTER (WHERE s.is_error), count(*) FILTER (WHERE s.guardrail_block AND s.trust = 'platform'),
                count(DISTINCT t.trace_id) FILTER (WHERE s.kind = 'human_handoff'), COALESCE(sum(s.cost) FILTER (WHERE s.trust = 'platform'), 0)
            FROM {_s}.traces t JOIN {_s}.spans s USING (trace_id)
            WHERE t.agent_id IS NOT NULL AND t.verified AND t.started_at >= $1 AND t.started_at < $2
            GROUP BY t.agent_id
            """,
            r => new AgentTotals(r.GetGuid(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetDecimal(5)),
            cancellationToken, from.ToUniversalTime(), to.ToUniversalTime());

    /// <inheritdoc />
    public async Task<IReadOnlyList<CapturedTrace>> UnscoredAsync(DateTimeOffset since, int limit, CancellationToken cancellationToken) =>
        await QueryAsync(
            $"""
            SELECT DISTINCT ON (s.trace_id) s.trace_id, t.agent_id, t.persona, s.content_input, s.content_output,
                EXTRACT(EPOCH FROM (t.ended_at - t.started_at))::double precision * 1000
            FROM {_s}.spans s JOIN {_s}.traces t USING (trace_id)
            WHERE s.content_output IS NOT NULL AND s.start_time >= $1
                AND NOT EXISTS (SELECT 1 FROM {_s}.online_scores o WHERE o.trace_id = s.trace_id)
            ORDER BY s.trace_id, s.start_time DESC
            LIMIT $2
            """,
            r => new CapturedTrace(r.GetString(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetString(4), r.GetDouble(5)),
            cancellationToken, since.ToUniversalTime(), limit);

    /// <summary>
    /// Key and count rows.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, long>> CountsAsync(string sql, object[] args, CancellationToken cancellationToken) =>
        (await QueryAsync(sql, r => (r.GetString(0), r.GetInt64(1)), cancellationToken, args)).ToDictionary(p => p.Item1, p => p.Item2, StringComparer.Ordinal);

    /// <summary>
    /// Key and sum rows.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, decimal>> SumsAsync(string sql, object[] args, CancellationToken cancellationToken) =>
        (await QueryAsync(sql, r => (r.GetString(0), decimal.Round(r.GetDecimal(1), 6)), cancellationToken, args)).ToDictionary(p => p.Item1, p => p.Item2, StringComparer.Ordinal);

    private static double? Double(NpgsqlDataReader r, int ordinal) => r.IsDBNull(ordinal) ? null : Convert.ToDouble(r.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);

    private static TraceSummary ReadTrace(NpgsqlDataReader r) => new(
        r.GetString(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetString(4),
        r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
        r.GetFieldValue<DateTimeOffset>(8), r.GetFieldValue<DateTimeOffset>(9), r.GetFieldValue<DateTimeOffset>(10));
}
