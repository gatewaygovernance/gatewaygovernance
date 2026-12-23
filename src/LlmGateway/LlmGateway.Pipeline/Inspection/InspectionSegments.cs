using System.Text.Json;
using System.Text.Json.Nodes;
using Platform.Guardrail.Contract;

namespace LlmGateway.Pipeline.Inspection;

/// <summary>
/// The text of one inspection, gathered from wherever it sits in a request or an answer, each piece with the way its
/// redacted form is written back. JSON (tool-call arguments, tool schemas, response formats) is parsed, and each string
/// or number is inspected decoded, after its property name (<c>name: value</c>), so <c>\uXXXX</c> escapes cannot hide a
/// match and a key still labels its value. A finding in a value redacts by rewriting that value; one in a property name,
/// or in text that cannot be rewritten (names and identifiers), blocks instead. Text that is not valid JSON is inspected
/// as text and fails closed as an inspection that could not run.
/// </summary>
public sealed class InspectionSegments
{
    private readonly List<InspectedSegment> _segments = [];
    private readonly List<(int WritableFrom, Action<string>? Write)> _writes = [];

    /// <summary>The segments, indexed in the order they were added.</summary>
    public IReadOnlyList<InspectedSegment> Segments => _segments;

    /// <summary>
    /// Adds text.
    /// </summary>
    /// <param name="text">Text.</param>
    /// <param name="write">Writes the redacted text back; <c>null</c> when the text cannot be rewritten, so a redaction blocks.</param>
    /// <param name="scanInjection">Whether prompt injection is looked for in it.</param>
    public void Add(string text, Action<string>? write, bool scanInjection = false) => Add(text, 0, write, scanInjection);

    /// <summary>
    /// Adds JSON text, such as tool-call arguments. Blank text holds nothing to inspect.
    /// </summary>
    /// <param name="json">JSON text.</param>
    /// <param name="write">Writes the redacted JSON back.</param>
    /// <param name="scanInjection">Whether prompt injection is looked for in it.</param>
    public void AddJson(string json, Action<string> write, bool scanInjection = false)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        JsonNode? root = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!HasDuplicateNames(document.RootElement)) root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
        }

        if (root is null && json.Trim() != "null")
        {
            _segments.Add(new InspectedSegment(_segments.Count, json, scanInjection, Uninspectable: true));
            _writes.Add((0, null));
            return;
        }

        Walk(root, null, node => root = node, () => write(root?.ToJsonString() ?? "null"), scanInjection);
    }

    /// <summary>
    /// Adds a JSON value, such as a tool's parameter schema.
    /// </summary>
    /// <param name="json">JSON value.</param>
    /// <param name="write">Writes the redacted value back.</param>
    /// <param name="scanInjection">Whether prompt injection is looked for in it.</param>
    public void AddJson(JsonElement json, Action<JsonElement> write, bool scanInjection = false) =>
        AddJson(json.GetRawText(), text =>
        {
            using var document = JsonDocument.Parse(text);
            write(document.RootElement.Clone());
        }, scanInjection);

    /// <summary>
    /// Returns whether a finding cannot be redacted where it was found, so that redacting it must block instead.
    /// </summary>
    /// <param name="finding">Finding.</param>
    /// <returns><c>true</c> for text without a writer, and for a finding that starts in a property name.</returns>
    public bool CannotRedact(GuardrailFindingV1 finding) =>
        _writes[finding.Segment] is var (writableFrom, write) && (write is null || finding.Start < writableFrom);

    /// <summary>
    /// Inspects the segments, refuses on a block, and writes every redacted segment back.
    /// </summary>
    /// <param name="inspector">Text inspector.</param>
    /// <param name="context">Call context.</param>
    /// <param name="hook">Hook.</param>
    /// <returns>A task completing when the redactions are written.</returns>
    /// <exception cref="Errors.LlmRejection">When inspection blocks.</exception>
    public async Task InspectAsync(TextInspector inspector, LlmContext context, string hook)
    {
        var decision = await inspector.InspectAsync(context, hook, _segments, unredactable: CannotRedact);
        if (decision.Block is { } block) throw block;
        foreach (var segment in _segments.Where(s => decision.Redactions.Any(r => r.Segment == s.Index)))
        {
            var (writableFrom, write) = _writes[segment.Index];
            write?.Invoke(TextInspector.Redact(segment.Text, decision.Redactions.Where(r => r.Segment == segment.Index))[writableFrom..]);
        }
    }

    /// <summary>
    /// Adds text of which only the part from <paramref name="writableFrom"/> is written back.
    /// </summary>
    private void Add(string text, int writableFrom, Action<string>? write, bool scanInjection)
    {
        _segments.Add(new InspectedSegment(_segments.Count, text, scanInjection));
        _writes.Add((writableFrom, write));
    }

    /// <summary>
    /// Returns whether an object anywhere in the value repeats a property name. Readers disagree on which repeat wins, so
    /// the copy inspected might not be the one the receiver uses: such JSON counts as not inspectable.
    /// </summary>
    private static bool HasDuplicateNames(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal).Any(g => g.Count() > 1)
                                || element.EnumerateObject().Any(p => HasDuplicateNames(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasDuplicateNames),
        _ => false,
    };

    /// <summary>
    /// Adds a JSON node's property names and scalar values; <paramref name="replace"/> swaps the node in its parent and
    /// <paramref name="commit"/> writes the whole document back.
    /// </summary>
    private void Walk(JsonNode? node, string? name, Action<JsonNode> replace, Action commit, bool scanInjection)
    {
        switch (node)
        {
            case JsonObject value:
                if (name is not null) Add(name, null, scanInjection);
                foreach (var (key, child) in value.ToList()) Walk(child, key, replaced => value[key] = replaced, commit, scanInjection);
                break;
            case JsonArray value:
                if (name is not null) Add(name, null, scanInjection);
                for (var i = 0; i < value.Count; i++)
                {
                    var at = i;
                    Walk(value[at], null, replaced => value[at] = replaced, commit, scanInjection);
                }

                break;
            case JsonValue value when value.GetValueKind() is JsonValueKind.String or JsonValueKind.Number:
                var label = name is null ? string.Empty : name + ": ";
                var text = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
                Add(label + text, label.Length, redacted =>
                {
                    replace(JsonValue.Create(redacted));
                    commit();
                }, scanInjection);
                break;
            default:
                if (name is not null) Add(name, null, scanInjection);
                break;
        }
    }
}
