using System.Text;
using System.Text.Json.Nodes;

namespace Gateway.Routing.Backend;

/// <summary>
/// Reads a backend response delivered as a Server-Sent Events stream (streamable HTTP) and returns the JSON-RPC
/// response whose id matches the request. Progress notifications go to the caller's handler, if any (MS-N07); other
/// events (server requests) are skipped. Bytes are counted as they are read, through a fixed-size buffer, so neither
/// the stream nor any one line can grow past the size limit before it is refused.
/// </summary>
public static class SseResponseReader
{
    /// <summary>Bytes read from the stream at a time.</summary>
    private const int ChunkBytes = 16 * 1024;

    /// <summary>
    /// Reads events until the matching response arrives or the stream ends.
    /// </summary>
    /// <param name="stream">Response stream.</param>
    /// <param name="requestId">Id of the request sent.</param>
    /// <param name="maxBytes">Largest total payload accepted (and so the longest line).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="onProgress">Receives each <c>notifications/progress</c> message, if given.</param>
    /// <returns>The matching JSON-RPC response object, or <c>null</c> if the stream ended without one.</returns>
    /// <exception cref="ResponseTooLargeException">When the stream exceeds <paramref name="maxBytes"/>.</exception>
    public static async Task<JsonObject?> ReadResponseAsync(Stream stream, string requestId, int maxBytes, CancellationToken cancellationToken, Func<JsonObject, Task>? onProgress = null)
    {
        var chunk = new byte[ChunkBytes];
        using var line = new MemoryStream();
        var data = new StringBuilder();
        long total = 0;
        var afterCarriageReturn = false;
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new ResponseTooLargeException();

            for (var i = 0; i < read; i++)
            {
                var b = chunk[i];
                var lineFeedAfterCarriageReturn = afterCarriageReturn && b == '\n';
                afterCarriageReturn = b == '\r';
                if (lineFeedAfterCarriageReturn) continue;
                if (b is not ((byte)'\n' or (byte)'\r'))
                {
                    line.WriteByte(b);
                    continue;
                }

                var message = EndLine(line, data);
                if (message is null) continue;
                if (IsResponse(message, requestId)) return message;
                if (onProgress is not null && message["method"]?.ToString() == "notifications/progress") await onProgress(message);
            }
        }

        if (line.Length > 0) EndLine(line, data);
        var last = data.Length > 0 ? Parse(data.ToString()) : null;
        return IsResponse(last, requestId) ? last : null;
    }

    /// <summary>
    /// Handles one complete line: a <c>data:</c> line is added to the event; a blank line ends the event, which is
    /// returned when it is a JSON object.
    /// </summary>
    private static JsonObject? EndLine(MemoryStream line, StringBuilder data)
    {
        var text = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
        line.SetLength(0);
        if (text.StartsWith("data:", StringComparison.Ordinal))
        {
            data.Append(text.AsSpan(5).TrimStart(' ')).Append('\n');
            return null;
        }

        if (text.Length > 0 || data.Length == 0) return null;
        var message = Parse(data.ToString());
        data.Clear();
        return message;
    }

    /// <summary>
    /// Parses an event payload, or returns <c>null</c> when it is not a JSON object.
    /// </summary>
    private static JsonObject? Parse(string payload)
    {
        try
        {
            return JsonNode.Parse(payload) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a message is the JSON-RPC response with the expected id.
    /// </summary>
    private static bool IsResponse(JsonObject? message, string requestId) =>
        message is not null && (message.ContainsKey("result") || message.ContainsKey("error")) && message["id"]?.ToString() == requestId;
}
