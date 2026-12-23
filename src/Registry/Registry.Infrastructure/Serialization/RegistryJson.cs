using System.Text.Json;
using System.Text.Json.Serialization;

namespace Registry.Infrastructure.Serialization;

/// <summary>
/// The single JSON serializer configuration used for audit snapshots, outbox payloads and profile hashing,
/// so stored JSON is stable and consistent across the registry.
/// </summary>
public static class RegistryJson
{
    /// <summary>
    /// camelCase properties, kebab-case enum names, compact output.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
        WriteIndented = false,
    };

    /// <summary>
    /// Serializes a value with <see cref="Options"/>.
    /// </summary>
    /// <param name="value">Value to serialize.</param>
    /// <returns>Compact JSON.</returns>
    public static string Serialize(object value) => JsonSerializer.Serialize(value, value.GetType(), Options);
}
