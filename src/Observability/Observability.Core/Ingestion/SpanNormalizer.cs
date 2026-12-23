using System.Globalization;
using Observability.Core.Model;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Trace.V1;
using Platform.Observability.Logging;

namespace Observability.Core.Ingestion;

/// <summary>
/// The result of normalizing one export.
/// </summary>
/// <param name="Spans">Spans to store.</param>
/// <param name="Rejected">Spans refused as malformed.</param>
/// <param name="DroppedAttributes">Attributes dropped by the allowlist.</param>
/// <param name="DroppedContent">Content attributes dropped by the capture policy.</param>
public sealed record NormalizedBatch(IReadOnlyList<SpanRecord> Spans, int Rejected, int DroppedAttributes, int DroppedContent);

/// <summary>
/// Turns OTLP spans into stored spans (ADR-0023 decisions 2 and 4). Every source is trusted only as far as it can be
/// verified, every stored string is masked, and content survives only when the policy allows it.
/// </summary>
/// <param name="options">Control-plane settings.</param>
/// <param name="redactor">Masks regulated data in stored strings (CP-02).</param>
internal sealed class SpanNormalizer(ObservabilityOptions options, LogRedactor redactor)
{
    private static readonly HashSet<string> LlmOperations = new(StringComparer.Ordinal) { "chat", "text_completion", "generate_content" };
    private static readonly HashSet<string> RetrievalOperations = new(StringComparer.Ordinal) { "embeddings", "retrieval", "retrieve" };
    private static readonly HashSet<string> DataAccessMethods = new(StringComparer.Ordinal) { "tools/call", "resources/read", "prompts/get" };

    /// <summary>
    /// Agent ids named by platform spans in an export, so the caller can look up which may keep content.
    /// </summary>
    /// <param name="request">Export.</param>
    /// <param name="workloadCaller">Whether the caller is a workload exporting directly.</param>
    /// <returns>Agent ids.</returns>
    public static IReadOnlySet<Guid> PlatformAgents(ExportTraceServiceRequest request, bool workloadCaller) =>
        request.ResourceSpans
            .Where(r => Trust(r, workloadCaller) == SourceTrust.Platform)
            .SelectMany(r => r.ScopeSpans.SelectMany(s => s.Spans))
            .Select(s => Attributes(s.Attributes))
            .Select(a => Guid.TryParse(First(a, AttributeNames.AgentId), out var id) ? id : (Guid?)null)
            .OfType<Guid>()
            .ToHashSet();

    /// <summary>
    /// Normalizes an export.
    /// </summary>
    /// <param name="request">Export.</param>
    /// <param name="workloadCaller">Whether the caller is a workload exporting directly; its spans are never platform.</param>
    /// <param name="contentAllowed">Whether an agent may keep content: known to the registry and handling no regulated data.</param>
    /// <param name="now">Ingestion time, the base of every expiry.</param>
    /// <returns>The spans to store and what was dropped.</returns>
    public NormalizedBatch Normalize(ExportTraceServiceRequest request, bool workloadCaller, Func<Guid, bool> contentAllowed, DateTimeOffset now)
    {
        var spans = new List<SpanRecord>();
        int rejected = 0, droppedAttributes = 0, droppedContent = 0;
        foreach (var resource in request.ResourceSpans)
        {
            var trust = Trust(resource, workloadCaller);
            var resourceAttributes = Attributes(resource.Resource?.Attributes);
            var service = resourceAttributes.GetValueOrDefault("service.name") ?? "unknown";
            foreach (var span in resource.ScopeSpans.SelectMany(s => s.Spans))
            {
                if (!IsValid(span))
                {
                    rejected++;
                    continue;
                }

                var record = Normalize(span, service, trust, contentAllowed, now, out var dropped, out var contentDropped);
                droppedAttributes += dropped;
                droppedContent += contentDropped;
                spans.Add(record);
            }
        }

        return new NormalizedBatch(spans, rejected, droppedAttributes, droppedContent);
    }

    /// <summary>
    /// Normalizes one span.
    /// </summary>
    private SpanRecord Normalize(Span span, string service, string trust, Func<Guid, bool> contentAllowed, DateTimeOffset now, out int dropped, out int contentDropped)
    {
        var attributes = Attributes(span.Attributes);
        var start = DateTimeOffset.UnixEpoch.AddTicks((long)(span.StartTimeUnixNano / 100));
        var agentId = Guid.TryParse(First(attributes, AttributeNames.AgentId), out var id) ? id : (Guid?)null;
        var operation = First(attributes, AttributeNames.Operation);
        var kind = Classify(span.Name, operation, service);
        var decision = First(attributes, AttributeNames.Decision);
        var inspection = First(attributes, AttributeNames.Inspection);
        var isError = span.Status?.Code == Status.Types.StatusCode.Error;
        var method = attributes.GetValueOrDefault("mcp.method.name");

        var keepContent = trust == SourceTrust.Platform && agentId is { } agent && contentAllowed(agent);
        var input = First(attributes, AttributeNames.ContentInput);
        var output = First(attributes, AttributeNames.ContentOutput);
        contentDropped = (keepContent ? 0 : (input is null ? 0 : 1) + (output is null ? 0 : 1)) + attributes.Keys.Count(AttributeNames.NeverStored.Contains);

        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        dropped = 0;
        foreach (var (key, value) in attributes)
        {
            if (AttributeNames.Typed.Contains(key) || AttributeNames.NeverStored.Contains(key)) continue;
            if (AttributeNames.LooksLikeContent(key))
            {
                contentDropped++;
                continue;
            }

            if (!AttributeNames.IsAllowed(key))
            {
                dropped++;
                continue;
            }

            kept[key] = Clean(value)!;
        }

        var auditRelevant = kind is SpanKinds.Tool or SpanKinds.HumanHandoff or SpanKinds.Guardrail
            || (kind == SpanKinds.Llm && trust == SourceTrust.Platform)
            || (method is not null && DataAccessMethods.Contains(method))
            || isError
            || (decision is not null && !string.Equals(decision, "allow", StringComparison.OrdinalIgnoreCase))
            || (inspection is not null && !string.Equals(inspection, "pass", StringComparison.OrdinalIgnoreCase));
        var retention = auditRelevant ? RetentionClasses.Audit : RetentionClasses.Debug;
        var expires = now.AddDays(auditRelevant ? options.AuditRetentionDays : options.DebugRetentionDays);
        var cached = Long(First(attributes, AttributeNames.CachedTokens));

        return new SpanRecord
        {
            TraceId = Convert.ToHexStringLower(span.TraceId.Span),
            SpanId = Convert.ToHexStringLower(span.SpanId.Span),
            ParentSpanId = span.ParentSpanId.Length == 8 ? Convert.ToHexStringLower(span.ParentSpanId.Span) : null,
            Name = Truncate(Mask(span.Name)!, AttributeNames.MaxValueLength),
            Kind = kind,
            Service = Truncate(service, 128),
            Trust = trust,
            StartTime = start,
            DurationMs = Math.Max(0, (span.EndTimeUnixNano - span.StartTimeUnixNano) / 1_000_000d),
            IsError = isError,
            StatusMessage = span.Status?.Message is { Length: > 0 } message ? Truncate(Mask(message)!, AttributeNames.MaxValueLength) : null,
            AgentId = agentId,
            AgentKey = Clean(First(attributes, AttributeNames.AgentKey)),
            Environment = Clean(First(attributes, AttributeNames.Environment)),
            Persona = Clean(First(attributes, AttributeNames.Persona)),
            SessionId = Clean(First(attributes, AttributeNames.Session)),
            SubjectPseudonym = Clean(First(attributes, AttributeNames.Subject)),
            Operation = Clean(operation),
            Provider = Clean(First(attributes, AttributeNames.Provider)),
            Model = Clean(First(attributes, AttributeNames.Model)),
            ModelVersion = Clean(First(attributes, AttributeNames.ModelVersion)),
            ResponseModel = Clean(First(attributes, AttributeNames.ResponseModel)),
            PromptVersion = Clean(First(attributes, AttributeNames.PromptVersion)),
            Tool = Clean(First(attributes, AttributeNames.Tool)),
            Server = Clean(First(attributes, AttributeNames.Server)),
            ServerVersion = Clean(First(attributes, AttributeNames.ServerVersion)),
            InputTokens = Long(First(attributes, AttributeNames.InputTokens)),
            OutputTokens = Long(First(attributes, AttributeNames.OutputTokens)),
            CachedTokens = cached,
            Cost = decimal.TryParse(First(attributes, AttributeNames.Cost), NumberStyles.Float, CultureInfo.InvariantCulture, out var cost) ? cost : null,
            Currency = Clean(First(attributes, AttributeNames.Currency)),
            FinishReason = Clean(First(attributes, AttributeNames.FinishReason)?.Split(',')[0]),
            Fallback = bool.TryParse(First(attributes, AttributeNames.Fallback), out var fallback) && fallback,
            CacheHit = cached > 0,
            TtftMs = Double(First(attributes, AttributeNames.Ttft)),
            UpstreamMs = Double(First(attributes, AttributeNames.Upstream)),
            GatewayMs = Double(First(attributes, AttributeNames.Gateway)),
            Decision = Clean(decision),
            Reason = Clean(First(attributes, AttributeNames.Reason)),
            OutcomeClass = Clean(First(attributes, AttributeNames.OutcomeClass)),
            InspectionOutcome = Clean(inspection),
            HandoffTrigger = Clean(First(attributes, AttributeNames.HandoffTrigger)),
            DataClasses = (First(attributes, AttributeNames.DataClasses) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(c => Clean(c)!).ToList(),
            Attributes = kept,
            ContentInput = keepContent ? Content(input) : null,
            ContentOutput = keepContent ? Content(output) : null,
            RetentionClass = retention,
            ExpiresAt = expires,
            ContentExpiresAt = keepContent && (input ?? output) is not null ? now.AddDays(options.ContentRetentionDays) : null,
        };
    }

    /// <summary>
    /// The span kind (OB-F01).
    /// </summary>
    internal static string Classify(string name, string? operation, string service)
    {
        if (name == "handoff" || name.StartsWith("handoff ", StringComparison.Ordinal)) return SpanKinds.HumanHandoff;
        if (operation == "invoke_agent" || name.StartsWith("invoke_agent", StringComparison.Ordinal) || name == "resume_agent") return SpanKinds.Agent;
        if (operation is not null && RetrievalOperations.Contains(operation)) return SpanKinds.Retrieval;
        if (operation is not null && LlmOperations.Contains(operation)) return SpanKinds.Llm;
        if (operation == "execute_tool") return SpanKinds.Tool;
        if (service.Contains("guardrail", StringComparison.OrdinalIgnoreCase) || name.Contains("inspect", StringComparison.OrdinalIgnoreCase)) return SpanKinds.Guardrail;
        return SpanKinds.Internal;
    }

    /// <summary>
    /// A resource's trust: a direct workload exporter is never platform, and an unmarked resource is a workload.
    /// </summary>
    private static string Trust(ResourceSpans resource, bool workloadCaller) =>
        !workloadCaller && Attributes(resource.Resource?.Attributes).GetValueOrDefault(SourceTrust.Attribute) == SourceTrust.Platform
            ? SourceTrust.Platform
            : SourceTrust.Workload;

    /// <summary>
    /// Whether a span has valid ids, a name and an end after its start.
    /// </summary>
    private static bool IsValid(Span span) =>
        span.TraceId.Length == 16 && span.SpanId.Length == 8 && span.TraceId.Span.ContainsAnyExcept((byte)0) && span.SpanId.Span.ContainsAnyExcept((byte)0)
        && span.Name.Length > 0 && span.EndTimeUnixNano >= span.StartTimeUnixNano && span.StartTimeUnixNano > 0;

    /// <summary>
    /// Flattens attributes to strings; arrays join with commas, maps and bytes are not kept.
    /// </summary>
    private static Dictionary<string, string> Attributes(IEnumerable<KeyValue>? attributes)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var attribute in attributes ?? [])
        {
            if (attribute.Key.Any(char.IsControl) || attribute.Key.Length > AttributeNames.MaxValueLength) continue;
            if (Text(attribute.Value) is { } text) result[attribute.Key] = text;
        }

        return result;
    }

    /// <summary>
    /// A value as text.
    /// </summary>
    private static string? Text(AnyValue? value) => value?.ValueCase switch
    {
        AnyValue.ValueOneofCase.StringValue => Storable(value.StringValue),
        AnyValue.ValueOneofCase.BoolValue => value.BoolValue ? "true" : "false",
        AnyValue.ValueOneofCase.IntValue => value.IntValue.ToString(CultureInfo.InvariantCulture),
        AnyValue.ValueOneofCase.DoubleValue => value.DoubleValue.ToString(CultureInfo.InvariantCulture),
        AnyValue.ValueOneofCase.ArrayValue => string.Join(",", value.ArrayValue.Values.Select(Text).OfType<string>()),
        _ => null,
    };

    /// <summary>
    /// The first present attribute among names.
    /// </summary>
    private static string? First(IReadOnlyDictionary<string, string> attributes, string[] names) =>
        names.Select(attributes.GetValueOrDefault).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    /// <summary>
    /// A short masked value for a typed column.
    /// </summary>
    private string? Clean(string? value) => value is null ? null : Truncate(Mask(value)!, AttributeNames.MaxValueLength);

    /// <summary>
    /// Masks and truncates captured content.
    /// </summary>
    private string? Content(string? value) => value is null ? null : Truncate(Mask(value)!, options.ContentMaxChars);

    /// <summary>
    /// Masks regulated data.
    /// </summary>
    private string? Mask(string? value) => redactor.Redact(value is null ? null : Storable(value));

    /// <summary>
    /// Text PostgreSQL can store: NUL removed and lone surrogates replaced, so one exporter's bytes can never fail a
    /// batch that carries other sources' spans.
    /// </summary>
    internal static string Storable(string value)
    {
        if (!value.Any(c => c == '\0' || char.IsSurrogate(c))) return value;
        var builder = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\0') continue;
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(c).Append(value[++i]);
            }
            else
            {
                builder.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
            }
        }

        return builder.ToString();
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static long? Long(string? value) => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static double? Double(string? value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
}
