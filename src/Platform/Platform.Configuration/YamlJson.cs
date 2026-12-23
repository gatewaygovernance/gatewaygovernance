using System.Globalization;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Platform.Configuration;

/// <summary>
/// Reads a YAML (or JSON) document as a <see cref="JsonNode"/>, so version-controlled YAML can be bound to the same
/// records the JSON APIs use. Plain scalars keep their YAML 1.2 core types (<c>true</c>, <c>null</c>, numbers);
/// quoted scalars are always strings.
/// </summary>
public static class YamlJson
{
    /// <summary>
    /// Parses a document.
    /// </summary>
    /// <param name="text">YAML or JSON text.</param>
    /// <param name="source">Name used in error messages.</param>
    /// <returns>The document as JSON, or <c>null</c> for an empty document.</returns>
    /// <exception cref="FormatException">When the YAML is malformed, has several documents, or uses non-string keys.</exception>
    public static JsonNode? Parse(string text, string source)
    {
        var stream = new YamlStream();
        try
        {
            using var reader = new StringReader(text);
            stream.Load(reader);
        }
        catch (YamlException ex)
        {
            throw new FormatException($"{source}: line {ex.Start.Line}, column {ex.Start.Column}: {ex.InnerException?.Message ?? ex.Message}", ex);
        }

        return stream.Documents.Count switch
        {
            0 => null,
            1 => Convert(stream.Documents[0].RootNode, source),
            _ => throw new FormatException($"{source}: expected one YAML document, found {stream.Documents.Count}."),
        };
    }

    /// <summary>
    /// Converts one YAML node.
    /// </summary>
    private static JsonNode? Convert(YamlNode node, string source) => node switch
    {
        YamlMappingNode mapping => Object(mapping, source),
        YamlSequenceNode sequence => new JsonArray([.. sequence.Children.Select(child => Convert(child, source))]),
        YamlScalarNode scalar => Scalar(scalar),
        _ => throw new FormatException($"{source}: unsupported YAML node at {node.Start}."),
    };

    /// <summary>
    /// Converts a mapping; keys must be scalars.
    /// </summary>
    private static JsonObject Object(YamlMappingNode mapping, string source)
    {
        var result = new JsonObject();
        foreach (var (key, value) in mapping.Children)
        {
            var name = (key as YamlScalarNode)?.Value ?? throw new FormatException($"{source}: mapping keys must be text, at {key.Start}.");
            result[name] = Convert(value, source);
        }

        return result;
    }

    /// <summary>
    /// Converts a scalar, typing plain values as the YAML core schema does.
    /// </summary>
    private static JsonNode? Scalar(YamlScalarNode scalar)
    {
        var value = scalar.Value ?? string.Empty;
        if (scalar.Style != ScalarStyle.Plain) return JsonValue.Create(value);
        return value switch
        {
            "" or "~" or "null" or "Null" or "NULL" => null,
            "true" or "True" or "TRUE" => JsonValue.Create(true),
            "false" or "False" or "FALSE" => JsonValue.Create(false),
            _ when long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer) => JsonValue.Create(integer),
            _ when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && value.Any(char.IsAsciiDigit) => JsonValue.Create(number),
            _ => JsonValue.Create(value),
        };
    }
}
