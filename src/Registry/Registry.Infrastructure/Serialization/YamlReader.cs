using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Registry.Infrastructure.Serialization;

/// <summary>
/// Shared YAML deserializer for configuration-as-code documents (compliance profiles, bulk imports).
/// Unknown keys are rejected so typos fail loudly. JSON input is accepted because JSON is valid YAML.
/// </summary>
public static class YamlReader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    /// <summary>
    /// Deserializes a YAML or JSON document.
    /// </summary>
    /// <typeparam name="T">Document type.</typeparam>
    /// <param name="text">Document text.</param>
    /// <returns>The deserialized document.</returns>
    /// <exception cref="InvalidDataException">When the document is empty or malformed.</exception>
    public static T Deserialize<T>(string text)
    {
        try
        {
            return Deserializer.Deserialize<T>(text) ?? throw new InvalidDataException("The document is empty.");
        }
        catch (YamlException ex)
        {
            throw new InvalidDataException($"Invalid document at line {ex.Start.Line}, column {ex.Start.Column}: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
    }
}
