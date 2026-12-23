using System.Text.RegularExpressions;

namespace Observability.Store;

/// <summary>
/// The control plane's tables. Indexes cover the dashboard and search paths: agent and time, session, subject, and
/// expiry for the purge (OB-N03).
/// </summary>
internal static partial class Schema
{
    /// <summary>
    /// Refuses a schema name that is not a plain identifier, since it is written into SQL.
    /// </summary>
    /// <param name="schema">Schema name.</param>
    /// <returns>The name.</returns>
    /// <exception cref="ArgumentException">When the name is not a plain lower-case identifier.</exception>
    public static string Validate(string schema) =>
        Identifier().IsMatch(schema) ? schema : throw new ArgumentException("The schema must be a lower-case identifier.", nameof(schema));

    /// <summary>
    /// The DDL, run under an advisory lock so replicas starting together do not race.
    /// </summary>
    /// <param name="s">Schema.</param>
    /// <returns>SQL.</returns>
    public static string Ddl(string s) => $"""
        SELECT pg_advisory_xact_lock(hashtext('{s}.schema'));
        CREATE SCHEMA IF NOT EXISTS {s};
        CREATE TABLE IF NOT EXISTS {s}.traces (
            trace_id text PRIMARY KEY,
            agent_id uuid,
            agent_key text,
            verified boolean NOT NULL DEFAULT false,
            environment text,
            persona text,
            session_id text,
            subject_pseudonym text,
            started_at timestamptz NOT NULL,
            ended_at timestamptz NOT NULL,
            expires_at timestamptz NOT NULL);
        CREATE INDEX IF NOT EXISTS traces_agent_started ON {s}.traces (agent_id, started_at);
        CREATE INDEX IF NOT EXISTS traces_session ON {s}.traces (session_id);
        CREATE INDEX IF NOT EXISTS traces_subject ON {s}.traces (subject_pseudonym);
        CREATE INDEX IF NOT EXISTS traces_started ON {s}.traces (started_at);
        CREATE TABLE IF NOT EXISTS {s}.spans (
            trace_id text NOT NULL,
            span_id text NOT NULL,
            parent_span_id text,
            name text NOT NULL,
            kind text NOT NULL,
            service text NOT NULL,
            trust text NOT NULL,
            start_time timestamptz NOT NULL,
            duration_ms double precision NOT NULL,
            is_error boolean NOT NULL,
            status_message text,
            agent_id uuid,
            agent_key text,
            environment text,
            persona text,
            session_id text,
            subject_pseudonym text,
            operation text,
            provider text,
            model text,
            model_version text,
            response_model text,
            prompt_version text,
            tool text,
            server text,
            server_version text,
            input_tokens bigint,
            output_tokens bigint,
            cached_tokens bigint,
            cost numeric,
            currency text,
            finish_reason text,
            fallback boolean NOT NULL,
            cache_hit boolean NOT NULL,
            ttft_ms double precision,
            upstream_ms double precision,
            gateway_ms double precision,
            decision text,
            reason text,
            outcome_class text,
            inspection_outcome text,
            handoff_trigger text,
            data_classes text[] NOT NULL,
            attributes jsonb NOT NULL,
            guardrail_block boolean NOT NULL,
            retention_class text NOT NULL,
            expires_at timestamptz NOT NULL,
            content_input text,
            content_output text,
            content_expires_at timestamptz,
            ingested_at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY (trace_id, span_id));
        CREATE INDEX IF NOT EXISTS spans_start ON {s}.spans (start_time);
        CREATE INDEX IF NOT EXISTS spans_expires ON {s}.spans (expires_at);
        CREATE INDEX IF NOT EXISTS spans_content_expires ON {s}.spans (content_expires_at) WHERE content_expires_at IS NOT NULL;
        CREATE TABLE IF NOT EXISTS {s}.feedback (
            id uuid PRIMARY KEY,
            trace_id text NOT NULL,
            span_id text,
            kind text NOT NULL,
            rating integer,
            comment text,
            author text NOT NULL,
            created_at timestamptz NOT NULL);
        CREATE INDEX IF NOT EXISTS feedback_trace ON {s}.feedback (trace_id);
        CREATE TABLE IF NOT EXISTS {s}.online_scores (
            trace_id text NOT NULL,
            dimension text NOT NULL,
            scorer text NOT NULL,
            passed boolean NOT NULL,
            score double precision NOT NULL,
            scored_at timestamptz NOT NULL,
            PRIMARY KEY (trace_id, dimension, scorer));
        CREATE TABLE IF NOT EXISTS {s}.packs (
            agent_id uuid PRIMARY KEY,
            body jsonb NOT NULL);
        CREATE TABLE IF NOT EXISTS {s}.replays (
            id uuid PRIMARY KEY,
            trace_id text NOT NULL,
            body jsonb NOT NULL,
            answer text,
            answer_expires_at timestamptz,
            created_at timestamptz NOT NULL);
        CREATE INDEX IF NOT EXISTS replays_trace ON {s}.replays (trace_id, created_at);
        CREATE TABLE IF NOT EXISTS {s}.health_reports (
            id uuid PRIMARY KEY,
            source text NOT NULL,
            generated_at timestamptz NOT NULL,
            received_at timestamptz NOT NULL,
            reported_by text NOT NULL,
            body jsonb NOT NULL);
        CREATE INDEX IF NOT EXISTS health_reports_source ON {s}.health_reports (source, generated_at DESC);
        """;

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex Identifier();
}
