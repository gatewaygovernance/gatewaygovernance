using Observability.Core.Ingestion;
using Observability.Core.Model;
using Observability.Tests.Infrastructure;
using Platform.Observability.Logging;

namespace Observability.Tests;

/// <summary>
/// Span normalization (ADR-0023 decisions 2 and 4): kinds, trust, the allowlist, masking and the content policy.
/// </summary>
public sealed class NormalizerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private readonly SpanNormalizer _normalizer = new(new ObservabilityOptions(), LogRedactor.Default);
    private readonly Guid _agent = Guid.NewGuid();

    /// <summary>Every span kind of the trace model is recognized (OB-F01, OB-F14).</summary>
    [Fact]
    public void SpanKinds_AreClassified()
    {
        Assert.Equal(SpanKinds.Agent, SpanNormalizer.Classify("invoke_agent claims", "invoke_agent", "claims-assistant"));
        Assert.Equal(SpanKinds.Llm, SpanNormalizer.Classify("chat", "chat", "llm-gateway"));
        Assert.Equal(SpanKinds.Tool, SpanNormalizer.Classify("tools/call claims_lookup", "execute_tool", "mcp-gateway"));
        Assert.Equal(SpanKinds.Retrieval, SpanNormalizer.Classify("embeddings", "embeddings", "llm-gateway"));
        Assert.Equal(SpanKinds.Guardrail, SpanNormalizer.Classify("POST /v1/inspect", null, "guardrail"));
        Assert.Equal(SpanKinds.Guardrail, SpanNormalizer.Classify("gateway.ResultInspection", null, "mcp-gateway"));
        Assert.Equal(SpanKinds.HumanHandoff, SpanNormalizer.Classify("handoff bounded_stop", null, "claims-assistant"));
        Assert.Equal(SpanKinds.Internal, SpanNormalizer.Classify("GET /healthz", null, "claims-assistant"));
    }

    /// <summary>Content is kept only from a platform source, for an agent that may keep it, and masked (OB-F05, OB-S01, CP-02).</summary>
    [Fact]
    public void ContentIsKept_OnlyWhenEveryConditionHolds()
    {
        var trace = Otlp.TraceId();
        var attributes = Otlp.Llm(_agent, prompt: "Reach me at pat@example.com", completion: "Noted.");
        attributes["gen_ai.system_instructions"] = "You are a claims assistant.";

        var kept = Normalize(Otlp.Request(Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", attributes))), allowed: true).Spans.Single();
        Assert.Contains("[REDACTED:", kept.ContentInput);
        Assert.DoesNotContain("pat@example.com", kept.ContentInput);
        Assert.Equal("Noted.", kept.ContentOutput);
        Assert.NotNull(kept.ContentExpiresAt);
        Assert.DoesNotContain(kept.Attributes, a => a.Key.StartsWith("gen_ai.system", StringComparison.Ordinal));

        var regulated = Normalize(Otlp.Request(Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", attributes))), allowed: false);
        Assert.Null(regulated.Spans.Single().ContentInput);
        Assert.Equal(3, regulated.DroppedContent);

        var workload = Normalize(Otlp.Request(Otlp.Workload("claims-assistant", Otlp.Span(trace, "chat", attributes))), allowed: true);
        Assert.Null(workload.Spans.Single().ContentOutput);

        var direct = _normalizer.Normalize(Otlp.Request(Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", attributes))), workloadCaller: true, _ => true, Now);
        Assert.Null(direct.Spans.Single().ContentOutput);
        Assert.Equal(SourceTrust.Workload, direct.Spans.Single().Trust);
    }

    /// <summary>Attributes outside the allowed namespaces are dropped and counted.</summary>
    [Fact]
    public void UnknownAttributes_AreDropped()
    {
        var attributes = Otlp.Tool(_agent);
        attributes["user.email"] = "pat@example.com";
        attributes["db.statement"] = "SELECT * FROM members";
        attributes["mcp_gateway.custom"] = "kept";

        var batch = Normalize(Otlp.Request(Otlp.Platform("mcp-gateway", Otlp.Span(Otlp.TraceId(), "tools/call claims_lookup", attributes))), allowed: false);
        var span = batch.Spans.Single();
        Assert.Equal(2, batch.DroppedAttributes);
        Assert.Equal("kept", span.Attributes["mcp_gateway.custom"]);
        Assert.False(span.Attributes.ContainsKey("user.email"));
        Assert.Equal("claims_lookup", span.Tool);
        Assert.Equal(["claims"], span.DataClasses);
        Assert.Equal(_agent, span.AgentId);
    }

    /// <summary>Content under any attribute name stays out of the generic store, and kept values are bounded.</summary>
    [Fact]
    public void ContentLikeAttributes_AreDropped()
    {
        var attributes = Otlp.Tool(_agent);
        attributes["gen_ai.prompt.0.content"] = "Member Jane asked about her claim";
        attributes["gen_ai.completion.0.content"] = "It was paid";
        attributes["agent.user_message"] = "free text";
        attributes["mcp_gateway.custom"] = new string('x', 1000);

        var batch = Normalize(Otlp.Request(Otlp.Workload("claims-assistant", Otlp.Span(Otlp.TraceId(), "tools/call claims_lookup", attributes))), allowed: true);
        var span = batch.Spans.Single();

        Assert.DoesNotContain(span.Attributes.Keys, k => k.Contains("prompt", StringComparison.Ordinal) || k.Contains("completion", StringComparison.Ordinal) || k.Contains("message", StringComparison.Ordinal));
        Assert.Equal(3, batch.DroppedContent);
        Assert.Equal(256, span.Attributes["mcp_gateway.custom"].Length);
    }

    /// <summary>Every stored string is masked, including names and status messages.</summary>
    [Fact]
    public void StringsAreMasked()
    {
        var attributes = Otlp.Tool(_agent);
        attributes["mcp_gateway.note"] = "member pat@example.com called";
        var span = Otlp.Span(Otlp.TraceId(), "lookup for pat@example.com", attributes, error: true);
        span.Status.Message = "failed for pat@example.com";

        var stored = Normalize(Otlp.Request(Otlp.Platform("mcp-gateway", span)), allowed: false).Spans.Single();
        Assert.DoesNotContain("pat@example.com", stored.Attributes["mcp_gateway.note"]);
        Assert.DoesNotContain("pat@example.com", stored.Name);
        Assert.DoesNotContain("pat@example.com", stored.StatusMessage);
    }

    /// <summary>A workload's agent claims stay unverified; a platform span establishes the trace's agent (OB-F04).</summary>
    [Fact]
    public void WorkloadClaims_AreUnverified()
    {
        var trace = Otlp.TraceId();
        var claimed = Guid.NewGuid();
        var workloadOnly = Normalize(Otlp.Request(Otlp.Workload("mcp-server", Otlp.Span(trace, "execute_tool", new Dictionary<string, object>
        {
            ["gen_ai.operation.name"] = "execute_tool", ["mcp_server.agent.id"] = claimed.ToString(),
        }))), allowed: false);
        Assert.False(TraceSummary.From(workloadOnly.Spans).Single().Verified);

        var mixed = Normalize(Otlp.Request(
            Otlp.Workload("mcp-server", Otlp.Span(trace, "execute_tool", new Dictionary<string, object> { ["mcp_server.agent.id"] = claimed.ToString() })),
            Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(_agent)))), allowed: false);
        var summary = TraceSummary.From(mixed.Spans).Single();
        Assert.True(summary.Verified);
        Assert.Equal(_agent, summary.AgentId);
        Assert.Equal("member", summary.Persona);
    }

    /// <summary>Malformed spans are rejected and counted, the rest stored.</summary>
    [Fact]
    public void MalformedSpans_AreRejected()
    {
        var bad = Otlp.Span(Otlp.TraceId(), "x", new Dictionary<string, object>());
        bad.TraceId = Google.Protobuf.ByteString.CopyFrom(new byte[16]);
        var batch = Normalize(Otlp.Request(Otlp.Platform("mcp-gateway", bad, Otlp.Span(Otlp.TraceId(), "ok", new Dictionary<string, object>()))), allowed: false);
        Assert.Equal(1, batch.Rejected);
        Assert.Single(batch.Spans);
    }

    /// <summary>Audit-relevant spans get the six-year class, others the debugging class (OB-O04, CP-O02).</summary>
    [Fact]
    public void Retention_FollowsTheClass()
    {
        var trace = Otlp.TraceId();
        var batch = Normalize(Otlp.Request(
            Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(_agent))),
            Otlp.Workload("claims-assistant", Otlp.Span(trace, "invoke_agent claims", Otlp.Agent("claims")))), allowed: false);
        var tool = batch.Spans.Single(s => s.Kind == SpanKinds.Tool);
        var agent = batch.Spans.Single(s => s.Kind == SpanKinds.Agent);
        Assert.Equal(RetentionClasses.Audit, tool.RetentionClass);
        Assert.Equal(Now.AddDays(ObservabilityOptions.AuditRetentionFloorDays), tool.ExpiresAt);
        Assert.Equal(RetentionClasses.Debug, agent.RetentionClass);
        Assert.Equal(Now.AddDays(30), agent.ExpiresAt);
    }

    /// <summary>Retention below six years for audit-relevant spans is refused at startup.</summary>
    [Fact]
    public void RetentionFloor_IsEnforced()
    {
        Assert.Throws<InvalidOperationException>(() => new ObservabilityOptions { AuditRetentionDays = 365 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ObservabilityOptions { ContentRetentionDays = 60 }.Validate());
        new ObservabilityOptions().Validate();
    }

    private NormalizedBatch Normalize(OpenTelemetry.Proto.Collector.Trace.V1.ExportTraceServiceRequest request, bool allowed) =>
        _normalizer.Normalize(request, workloadCaller: false, _ => allowed, Now);
}
