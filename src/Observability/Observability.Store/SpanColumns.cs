using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Observability.Core.Model;

namespace Observability.Store;

/// <summary>
/// The span table's columns and how each maps to <see cref="SpanRecord"/>, defined once for writes and reads.
/// </summary>
internal static class SpanColumns
{
    private static readonly (string Column, Func<SpanRecord, object?> Value)[] Columns =
    [
        ("trace_id", s => s.TraceId), ("span_id", s => s.SpanId), ("parent_span_id", s => s.ParentSpanId), ("name", s => s.Name), ("kind", s => s.Kind),
        ("service", s => s.Service), ("trust", s => s.Trust), ("start_time", s => s.StartTime.ToUniversalTime()), ("duration_ms", s => s.DurationMs),
        ("is_error", s => s.IsError), ("status_message", s => s.StatusMessage), ("agent_id", s => s.AgentId), ("agent_key", s => s.AgentKey),
        ("environment", s => s.Environment), ("persona", s => s.Persona), ("session_id", s => s.SessionId), ("subject_pseudonym", s => s.SubjectPseudonym),
        ("operation", s => s.Operation), ("provider", s => s.Provider), ("model", s => s.Model), ("model_version", s => s.ModelVersion),
        ("response_model", s => s.ResponseModel), ("prompt_version", s => s.PromptVersion), ("tool", s => s.Tool), ("server", s => s.Server),
        ("server_version", s => s.ServerVersion), ("input_tokens", s => s.InputTokens), ("output_tokens", s => s.OutputTokens), ("cached_tokens", s => s.CachedTokens),
        ("cost", s => s.Cost), ("currency", s => s.Currency), ("finish_reason", s => s.FinishReason), ("fallback", s => s.Fallback), ("cache_hit", s => s.CacheHit),
        ("ttft_ms", s => s.TtftMs), ("upstream_ms", s => s.UpstreamMs), ("gateway_ms", s => s.GatewayMs), ("decision", s => s.Decision), ("reason", s => s.Reason),
        ("outcome_class", s => s.OutcomeClass), ("inspection_outcome", s => s.InspectionOutcome), ("handoff_trigger", s => s.HandoffTrigger),
        ("data_classes", s => s.DataClasses.ToArray()), ("attributes", s => JsonSerializer.Serialize(s.Attributes)), ("guardrail_block", s => s.IsGuardrailBlock),
        ("retention_class", s => s.RetentionClass), ("expires_at", s => s.ExpiresAt.ToUniversalTime()),
        ("content_input", s => s.ContentInput), ("content_output", s => s.ContentOutput), ("content_expires_at", s => s.ContentExpiresAt?.ToUniversalTime()),
    ];

    /// <summary>Columns read back for a trace view: everything but content.</summary>
    public static readonly string Readable = string.Join(", ", Columns.Select(c => c.Column).Where(c => !c.StartsWith("content_", StringComparison.Ordinal) && c != "guardrail_block"));

    /// <summary>
    /// An idempotent insert of one span. A platform span replaces a workload span that claimed its ids first (any
    /// server that receives a call learns the gateway's span id from <c>traceparent</c>); nothing else is overwritten.
    /// </summary>
    /// <param name="schema">Schema.</param>
    /// <param name="span">Span.</param>
    /// <returns>The command.</returns>
    public static NpgsqlBatchCommand Insert(string schema, SpanRecord span)
    {
        var command = new NpgsqlBatchCommand(
            $"INSERT INTO {schema}.spans ({string.Join(", ", Columns.Select(c => c.Column))}) VALUES ({string.Join(", ", Columns.Select((_, i) => $"${i + 1}"))}) " +
            "ON CONFLICT (trace_id, span_id) DO UPDATE SET " +
            string.Join(", ", Columns.Where(c => c.Column is not ("trace_id" or "span_id")).Select(c => $"{c.Column} = EXCLUDED.{c.Column}")) +
            $" WHERE {schema}.spans.trust = '{SourceTrust.Workload}' AND EXCLUDED.trust = '{SourceTrust.Platform}'");
        foreach (var (column, value) in Columns)
        {
            command.Parameters.Add(column == "attributes"
                ? new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = value(span)! }
                : new NpgsqlParameter { Value = value(span) ?? DBNull.Value });
        }

        return command;
    }

    /// <summary>
    /// Reads a span selected with <see cref="Readable"/>.
    /// </summary>
    /// <param name="r">Reader.</param>
    /// <returns>The span.</returns>
    public static SpanRecord Read(NpgsqlDataReader r) => new()
    {
        TraceId = r.GetString(r.GetOrdinal("trace_id")),
        SpanId = r.GetString(r.GetOrdinal("span_id")),
        ParentSpanId = Get<string>(r, "parent_span_id"),
        Name = r.GetString(r.GetOrdinal("name")),
        Kind = r.GetString(r.GetOrdinal("kind")),
        Service = r.GetString(r.GetOrdinal("service")),
        Trust = r.GetString(r.GetOrdinal("trust")),
        StartTime = r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("start_time")),
        DurationMs = r.GetDouble(r.GetOrdinal("duration_ms")),
        IsError = r.GetBoolean(r.GetOrdinal("is_error")),
        StatusMessage = Get<string>(r, "status_message"),
        AgentId = Value<Guid>(r, "agent_id"),
        AgentKey = Get<string>(r, "agent_key"),
        Environment = Get<string>(r, "environment"),
        Persona = Get<string>(r, "persona"),
        SessionId = Get<string>(r, "session_id"),
        SubjectPseudonym = Get<string>(r, "subject_pseudonym"),
        Operation = Get<string>(r, "operation"),
        Provider = Get<string>(r, "provider"),
        Model = Get<string>(r, "model"),
        ModelVersion = Get<string>(r, "model_version"),
        ResponseModel = Get<string>(r, "response_model"),
        PromptVersion = Get<string>(r, "prompt_version"),
        Tool = Get<string>(r, "tool"),
        Server = Get<string>(r, "server"),
        ServerVersion = Get<string>(r, "server_version"),
        InputTokens = Value<long>(r, "input_tokens"),
        OutputTokens = Value<long>(r, "output_tokens"),
        CachedTokens = Value<long>(r, "cached_tokens"),
        Cost = Value<decimal>(r, "cost"),
        Currency = Get<string>(r, "currency"),
        FinishReason = Get<string>(r, "finish_reason"),
        Fallback = r.GetBoolean(r.GetOrdinal("fallback")),
        CacheHit = r.GetBoolean(r.GetOrdinal("cache_hit")),
        TtftMs = Value<double>(r, "ttft_ms"),
        UpstreamMs = Value<double>(r, "upstream_ms"),
        GatewayMs = Value<double>(r, "gateway_ms"),
        Decision = Get<string>(r, "decision"),
        Reason = Get<string>(r, "reason"),
        OutcomeClass = Get<string>(r, "outcome_class"),
        InspectionOutcome = Get<string>(r, "inspection_outcome"),
        HandoffTrigger = Get<string>(r, "handoff_trigger"),
        DataClasses = r.GetFieldValue<string[]>(r.GetOrdinal("data_classes")),
        Attributes = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(r.GetOrdinal("attributes"))) ?? [],
        RetentionClass = r.GetString(r.GetOrdinal("retention_class")),
        ExpiresAt = r.GetFieldValue<DateTimeOffset>(r.GetOrdinal("expires_at")),
    };

    /// <summary>
    /// A nullable reference column.
    /// </summary>
    public static T? Get<T>(NpgsqlDataReader r, string column)
        where T : class
    {
        var ordinal = r.GetOrdinal(column);
        return r.IsDBNull(ordinal) ? null : r.GetFieldValue<T>(ordinal);
    }

    /// <summary>
    /// A nullable value column.
    /// </summary>
    public static T? Value<T>(NpgsqlDataReader r, string column)
        where T : struct
    {
        var ordinal = r.GetOrdinal(column);
        return r.IsDBNull(ordinal) ? null : r.GetFieldValue<T>(ordinal);
    }
}
