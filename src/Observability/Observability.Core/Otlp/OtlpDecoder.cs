using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Observability.Core.Otlp;

/// <summary>
/// Decodes OTLP/HTTP trace exports in either encoding the specification defines (OB-I01): binary protobuf, the default
/// of every SDK and collector, and JSON, whose trace and span ids are hex rather than protobuf JSON's base64.
/// </summary>
internal static class OtlpDecoder
{
    /// <summary>Media type of binary protobuf exports.</summary>
    public const string Protobuf = "application/x-protobuf";

    /// <summary>Media type of JSON exports.</summary>
    public const string Json = "application/json";

    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));
    private static readonly string[] IdFields = ["traceId", "spanId", "parentSpanId"];

    /// <summary>
    /// Whether a content type is JSON.
    /// </summary>
    /// <param name="contentType">Request content type.</param>
    /// <returns><c>true</c> for JSON.</returns>
    public static bool IsJson(string? contentType) => contentType?.StartsWith(Json, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Decodes an export request.
    /// </summary>
    /// <param name="body">Request body.</param>
    /// <param name="contentType">Request content type.</param>
    /// <returns>The request.</returns>
    /// <exception cref="FormatException">When the body is not a valid export in that encoding.</exception>
    public static ExportTraceServiceRequest Decode(byte[] body, string? contentType)
    {
        try
        {
            return IsJson(contentType) ? ParseJson(body) : ExportTraceServiceRequest.Parser.ParseFrom(body);
        }
        catch (Exception ex) when (ex is InvalidProtocolBufferException or InvalidJsonException or JsonException)
        {
            throw new FormatException("The body is not an OTLP trace export.", ex);
        }
    }

    /// <summary>
    /// Encodes the response in the request's encoding, reporting rejected spans as a partial success.
    /// </summary>
    /// <param name="rejected">Spans rejected.</param>
    /// <param name="message">Why, when any were rejected.</param>
    /// <param name="json">Whether the request was JSON.</param>
    /// <returns>Body bytes.</returns>
    public static byte[] Response(int rejected, string? message, bool json)
    {
        var response = new ExportTraceServiceResponse();
        if (rejected > 0) response.PartialSuccess = new ExportTracePartialSuccess { RejectedSpans = rejected, ErrorMessage = message ?? string.Empty };
        return json ? System.Text.Encoding.UTF8.GetBytes(JsonFormatter.Default.Format(response)) : response.ToByteArray();
    }

    /// <summary>
    /// Parses OTLP JSON: ids are rewritten from hex to base64 so the protobuf JSON parser reads them.
    /// </summary>
    private static ExportTraceServiceRequest ParseJson(byte[] body)
    {
        var node = JsonNode.Parse(body) ?? throw new JsonException("Empty body.");
        RewriteIds(node);
        return Parser.Parse<ExportTraceServiceRequest>(node.ToJsonString());
    }

    /// <summary>
    /// Rewrites every hex id field in place.
    /// </summary>
    private static void RewriteIds(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var field in IdFields)
                {
                    if (obj[field] is JsonValue value && value.TryGetValue<string>(out var hex) && hex.Length > 0) obj[field] = HexToBase64(hex);
                }

                foreach (var child in obj.Select(p => p.Value).OfType<JsonNode>().ToList()) RewriteIds(child);
                break;
            case JsonArray array:
                foreach (var child in array.OfType<JsonNode>()) RewriteIds(child);
                break;
        }
    }

    /// <summary>
    /// Converts a hex id; a value that is not hex is left as it is and fails later as an invalid id.
    /// </summary>
    private static string HexToBase64(string hex)
    {
        try
        {
            return Convert.ToBase64String(Convert.FromHexString(hex));
        }
        catch (FormatException)
        {
            return hex;
        }
    }
}
