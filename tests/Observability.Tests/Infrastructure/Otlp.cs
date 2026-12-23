using System.Net.Http.Headers;
using System.Security.Cryptography;
using Google.Protobuf;
using Observability.Core.Model;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Observability.Tests.Infrastructure;

/// <summary>
/// Builds OTLP exports the way each platform component and SDK emits them.
/// </summary>
internal static class Otlp
{
    public static string TraceId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public static string SpanId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public static ExportTraceServiceRequest Request(params ResourceSpans[] resources)
    {
        var request = new ExportTraceServiceRequest();
        request.ResourceSpans.AddRange(resources);
        return request;
    }

    /// <summary>
    /// A resource's spans, marked with the trust the collector would stamp.
    /// </summary>
    public static ResourceSpans Resource(string service, string? trust, params Span[] spans)
    {
        var resource = new Resource();
        resource.Attributes.Add(Attribute("service.name", service));
        if (trust is not null) resource.Attributes.Add(Attribute(SourceTrust.Attribute, trust));
        var scope = new ScopeSpans();
        scope.Spans.AddRange(spans);
        var result = new ResourceSpans { Resource = resource };
        result.ScopeSpans.Add(scope);
        return result;
    }

    public static ResourceSpans Platform(string service, params Span[] spans) => Resource(service, SourceTrust.Platform, spans);

    public static ResourceSpans Workload(string service, params Span[] spans) => Resource(service, SourceTrust.Workload, spans);

    public static Span Span(string traceId, string name, IReadOnlyDictionary<string, object> attributes, string? parent = null, DateTimeOffset? start = null, double ms = 10, bool error = false, string? spanId = null)
    {
        var begin = (ulong)(start ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() * 1_000_000UL;
        var span = new Span
        {
            TraceId = ByteString.CopyFrom(Convert.FromHexString(traceId)),
            SpanId = ByteString.CopyFrom(Convert.FromHexString(spanId ?? SpanId())),
            Name = name,
            Kind = OpenTelemetry.Proto.Trace.V1.Span.Types.SpanKind.Internal,
            StartTimeUnixNano = begin,
            EndTimeUnixNano = begin + (ulong)(ms * 1_000_000),
            Status = new Status { Code = error ? Status.Types.StatusCode.Error : Status.Types.StatusCode.Ok },
        };
        if (parent is not null) span.ParentSpanId = ByteString.CopyFrom(Convert.FromHexString(parent));
        span.Attributes.AddRange(attributes.Select(a => Attribute(a.Key, a.Value)));
        return span;
    }

    /// <summary>A model call as the LLM gateway records it.</summary>
    public static Dictionary<string, object> Llm(Guid agent, string persona = "member", string version = "2026-06-01", string? response = "claims-model-2026-06-01",
        long input = 100, long output = 50, double cost = 0.01, string finish = "stop", string? prompt = null, string? completion = null, string? inspection = "pass", bool fallback = false)
    {
        var attributes = new Dictionary<string, object>
        {
            ["gen_ai.operation.name"] = "chat", ["gen_ai.provider.name"] = "azure.ai.openai", ["gen_ai.request.model"] = "claims-model",
            ["llm_gateway.model.version"] = version, ["llm_gateway.agent.id"] = agent.ToString(), ["llm_gateway.persona"] = persona,
            ["llm_gateway.subject.pseudonym"] = "p-0123456789abcdef", ["llm_gateway.agent.environment"] = "prod", ["llm_gateway.prompt.version"] = "claims@3",
            ["gen_ai.usage.input_tokens"] = input, ["gen_ai.usage.output_tokens"] = output, ["llm_gateway.cost"] = cost, ["llm_gateway.cost.currency"] = "USD",
            ["gen_ai.response.finish_reasons"] = new[] { finish }, ["llm_gateway.decision"] = "allow", ["llm_gateway.fallback"] = fallback,
        };
        if (response is not null) attributes["gen_ai.response.model"] = response;
        if (inspection is not null) attributes["llm_gateway.inspection.outcome"] = inspection;
        if (prompt is not null) attributes["gen_ai.input.messages"] = prompt;
        if (completion is not null) attributes["gen_ai.output.messages"] = completion;
        return attributes;
    }

    /// <summary>A tool call as the MCP gateway records it.</summary>
    public static Dictionary<string, object> Tool(Guid agent, string tool = "claims_lookup", string decision = "allow", string persona = "member", string? session = "s-hash-1") =>
        new()
        {
            ["gen_ai.operation.name"] = "execute_tool", ["gen_ai.tool.name"] = tool, ["mcp.method.name"] = "tools/call", ["mcp_gateway.agent.id"] = agent.ToString(),
            ["mcp_gateway.persona"] = persona, ["mcp_gateway.server.key"] = "claims", ["mcp_gateway.server.version"] = "1.4.0", ["mcp_gateway.decision"] = decision,
            ["mcp_gateway.data_classes"] = new[] { "claims" }, ["mcp_gateway.subject.pseudonym"] = "p-0123456789abcdef", ["mcp_gateway.inspection.outcome"] = "pass",
            ["mcp.session.id"] = session ?? string.Empty,
        };

    /// <summary>An agent turn as the agent SDK records it.</summary>
    public static Dictionary<string, object> Agent(string key, string conversation = "conv-1", string status = "completed") =>
        new() { ["gen_ai.operation.name"] = "invoke_agent", ["gen_ai.agent.name"] = key, ["agent.persona"] = "member", ["gen_ai.conversation.id"] = conversation, ["agent.turn.status"] = status };

    public static ByteArrayContent Protobuf(ExportTraceServiceRequest request)
    {
        var content = new ByteArrayContent(request.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        return content;
    }

    private static KeyValue Attribute(string key, object value) => new() { Key = key, Value = Value(value) };

    private static AnyValue Value(object value) => value switch
    {
        string s => new AnyValue { StringValue = s },
        bool b => new AnyValue { BoolValue = b },
        int i => new AnyValue { IntValue = i },
        long l => new AnyValue { IntValue = l },
        double d => new AnyValue { DoubleValue = d },
        string[] array => Array(array),
        _ => throw new ArgumentException($"Unsupported attribute value {value.GetType()}."),
    };

    private static AnyValue Array(string[] values)
    {
        var array = new ArrayValue();
        array.Values.AddRange(values.Select(v => new AnyValue { StringValue = v }));
        return new AnyValue { ArrayValue = array };
    }
}
