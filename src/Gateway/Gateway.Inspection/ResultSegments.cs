using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Gateway.Core.Inspection;

namespace Gateway.Inspection;

/// <summary>
/// The inspectable text of what a server returns, per result shape (rebuilt first by <see cref="ResultAllowlist"/>, so
/// nothing else reaches the agent). Each segment remembers where it came from so redaction can write it back. Binary
/// items (images, audio, non-text blobs) cannot be inspected and are counted; blobs with a text media type are decoded
/// and inspected, and one that does not decode as UTF-8 is listed in <see cref="UndecodableSegments"/> so inspection
/// fails closed on it.
/// <list type="bullet">
/// <item>Content blocks: text, a resource link's URI, name, title and description, and an embedded resource's URI and
/// text (or text blob).</item>
/// <item>Tool results: every content block, and every string, number and object key in <c>structuredContent</c> (any
/// JSON value since 2026-07-28, including a bare string or number).</item>
/// <item>Prompts: the description and every message's content.</item>
/// <item>Resource reads: every content item's URI and text (or text blob).</item>
/// <item><see cref="All"/>: every string of a document, for server-authored input requests.</item>
/// </list>
/// </summary>
public sealed class ResultSegments
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly string[] LinkFields = ["uri", "name", "title", "description"];

    private readonly List<(TextSegment Segment, Action<string> Replace)> _segments = [];
    private readonly List<int> _undecodable = [];

    /// <summary>
    /// Collects the segments of a tool result.
    /// </summary>
    /// <param name="result">The <c>result</c> object of a <c>tools/call</c> response.</param>
    public ResultSegments(JsonNode result)
    {
        AddContents(result["content"]);
        if (result["structuredContent"] is { } structured) Walk(structured, structuredContent: true);
    }

    /// <summary>
    /// Creates an empty collection.
    /// </summary>
    private ResultSegments()
    {
    }

    /// <summary>Text segments, in document order.</summary>
    public IReadOnlyList<TextSegment> Segments => _segments.Select(s => s.Segment).ToList();

    /// <summary>Total characters across segments.</summary>
    public long TotalCharacters => _segments.Sum(s => (long)s.Segment.Text.Length);

    /// <summary>Content items that could not be inspected (binary).</summary>
    public int UninspectedItems { get; private set; }

    /// <summary>Segments holding a text blob that is not valid base64 UTF-8 (kept raw), which cannot be inspected.</summary>
    public IReadOnlyList<int> UndecodableSegments => _undecodable;

    /// <summary>
    /// Collects the segments of a tool result.
    /// </summary>
    /// <param name="result">The <c>result</c> object of a <c>tools/call</c> response.</param>
    /// <returns>The segments.</returns>
    public static ResultSegments ForTool(JsonNode result) => new(result);

    /// <summary>
    /// Collects the segments of a rendered prompt: everything the agent's model will read.
    /// </summary>
    /// <param name="result">The <c>result</c> object of a <c>prompts/get</c> response.</param>
    /// <returns>The segments.</returns>
    public static ResultSegments ForPrompt(JsonNode result)
    {
        var segments = new ResultSegments();
        if (result is JsonObject obj) segments.AddString(obj, "description");
        foreach (var message in (result["messages"] as JsonArray ?? []).OfType<JsonObject>())
        {
            switch (message["content"])
            {
                case JsonObject item:
                    segments.AddContent(item);
                    break;
                case JsonArray items:
                    segments.AddContents(items);
                    break;
            }
        }

        return segments;
    }

    /// <summary>
    /// Collects the segments of a resource read: URIs and text contents (and text blobs) are inspected; binary blobs are
    /// counted.
    /// </summary>
    /// <param name="result">The <c>result</c> object of a <c>resources/read</c> response.</param>
    /// <returns>The segments.</returns>
    public static ResultSegments ForResource(JsonNode result)
    {
        var segments = new ResultSegments();
        foreach (var content in (result["contents"] as JsonArray ?? []).OfType<JsonObject>()) segments.AddResourceContents(content);
        return segments;
    }

    /// <summary>
    /// Collects every string value of a JSON object or array (e.g. the <c>inputRequests</c> of an interim result, whose
    /// messages, prompts and schema descriptions are all written by the server and read by the agent or its user).
    /// </summary>
    /// <param name="document">Document to inspect.</param>
    /// <returns>The segments.</returns>
    public static ResultSegments All(JsonNode document)
    {
        var segments = new ResultSegments();
        segments.Walk(document, structuredContent: false);
        return segments;
    }

    /// <summary>
    /// Replaces a segment's text in the result.
    /// </summary>
    /// <param name="index">Segment index.</param>
    /// <param name="text">New text.</param>
    public void Replace(int index, string text) => _segments[index].Replace(text);

    /// <summary>
    /// Adds every content block of an array.
    /// </summary>
    private void AddContents(JsonNode? items)
    {
        foreach (var item in (items as JsonArray ?? []).OfType<JsonObject>()) AddContent(item);
    }

    /// <summary>
    /// Adds one MCP content block: text, a resource link's text fields, or an embedded resource; anything else (images,
    /// audio) is counted as uninspected.
    /// </summary>
    private void AddContent(JsonObject item)
    {
        switch (ContentAllowlist.String(item, "type"))
        {
            case "resource_link":
                foreach (var field in LinkFields) AddString(item, field);
                break;
            case "resource" when item["resource"] is JsonObject resource:
                AddResourceContents(resource);
                break;
            default:
                if (ContentAllowlist.String(item, "text") is not null) AddString(item, "text");
                else UninspectedItems++;
                break;
        }
    }

    /// <summary>
    /// Adds resource contents: the URI, and the text or a text blob; a binary blob is counted as uninspected.
    /// </summary>
    private void AddResourceContents(JsonObject contents)
    {
        AddString(contents, "uri");
        if (ContentAllowlist.String(contents, "text") is not null) AddString(contents, "text");
        else if (ContentAllowlist.String(contents, "blob") is { } blob && MediaTypes.IsText(ContentAllowlist.String(contents, "mimeType"))) AddTextBlob(contents, blob);
        else UninspectedItems++;
    }

    /// <summary>
    /// Adds a text blob as its decoded text; one that does not decode is added raw and marked undecodable. Either way a
    /// replacement is written back base64-encoded.
    /// </summary>
    private void AddTextBlob(JsonObject owner, string blob)
    {
        string? text;
        try
        {
            text = StrictUtf8.GetString(Convert.FromBase64String(blob));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            text = null;
        }

        if (text is null) _undecodable.Add(_segments.Count);
        Add(text ?? blob, replacement => owner["blob"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(replacement)));
    }

    /// <summary>
    /// Adds every string under a node and, in structured content, every number and object key too.
    /// </summary>
    private void Walk(JsonNode node, bool structuredContent)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (structuredContent) Add(key, replacement => Rename(obj, key, replacement));
                    if (obj[key] is { } child) Walk(child, structuredContent);
                }

                break;
            case JsonArray array:
                foreach (var child in array.ToList().OfType<JsonNode>()) Walk(child, structuredContent);
                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                Add(value.GetValue<string>(), replacement => value.ReplaceWith(replacement));
                break;
            case JsonValue value when structuredContent && value.GetValueKind() == JsonValueKind.Number:
                Add(value.ToJsonString(), replacement => value.ReplaceWith(replacement));
                break;
        }
    }

    /// <summary>
    /// Renames an object key to its redacted form, keeping the value (under a distinct name if the redacted form is
    /// already taken).
    /// </summary>
    private static void Rename(JsonObject owner, string key, string replacement)
    {
        if (key == replacement || !owner.TryGetPropertyValue(key, out var value)) return;
        owner.Remove(key);
        var name = replacement;
        for (var n = 2; owner.ContainsKey(name); n++) name = $"{replacement}#{n}";
        owner[name] = value;
    }

    /// <summary>
    /// Adds an object's string property, if it has one.
    /// </summary>
    private void AddString(JsonObject owner, string key)
    {
        if (ContentAllowlist.String(owner, key) is { } text) Add(text, replacement => owner[key] = replacement);
    }

    /// <summary>
    /// Adds one segment.
    /// </summary>
    private void Add(string text, Action<string> replace) => _segments.Add((new TextSegment(_segments.Count, text), replace));
}
