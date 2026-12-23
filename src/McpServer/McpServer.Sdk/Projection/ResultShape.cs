using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using McpServer.Sdk.Governance;

namespace McpServer.Sdk.Projection;

/// <summary>
/// The projection rules of a tool's result type, by JSON property name: which properties carry
/// <see cref="VisibleToAttribute"/> or <see cref="IdentifierAttribute"/>, and the rules of nested objects and collection
/// items. Built once from the type with
/// the same serializer options the result is written with, so names always match the JSON.
/// </summary>
public sealed class ResultShape
{
    private const int MaxDepth = 16;

    private ResultShape(IReadOnlyDictionary<string, ShapeField> fields, ResultShape? items)
    {
        Fields = fields;
        Items = items;
    }

    /// <summary>Object properties by JSON name.</summary>
    public IReadOnlyDictionary<string, ShapeField> Fields { get; }

    /// <summary>Rules of collection items, when the type is a collection.</summary>
    public ResultShape? Items { get; }

    /// <summary>Whether any rule applies anywhere in the shape.</summary>
    public bool HasRules => Items?.HasRules == true || Fields.Values.Any(f => f.IsWithheld || f.Shape?.HasRules == true);

    /// <summary>
    /// Builds the shape of a type.
    /// </summary>
    /// <param name="type">Result type.</param>
    /// <param name="options">Serializer options the result is written with.</param>
    /// <returns>The shape.</returns>
    /// <exception cref="InvalidOperationException">When the type nests too deeply or carries members projection cannot see.</exception>
    public static ResultShape For(Type type, JsonSerializerOptions options) => Build(type, options, 0) ?? new ResultShape(new Dictionary<string, ShapeField>(), null);

    /// <summary>
    /// Every visibility rule in the shape (for validation).
    /// </summary>
    /// <returns>The rules.</returns>
    public IEnumerable<VisibleToAttribute> Rules() =>
        Fields.Values.SelectMany(f => (f.Visibility is { } rule ? [rule] : Array.Empty<VisibleToAttribute>()).Concat(f.Shape?.Rules() ?? []))
            .Concat(Items?.Rules() ?? []);

    /// <summary>
    /// Every identifier rule in the shape (for validation and observed data classes).
    /// </summary>
    /// <returns>The rules.</returns>
    public IEnumerable<IdentifierAttribute> Identifiers() =>
        Fields.Values.SelectMany(f => (f.Identifier is { } rule ? [rule] : Array.Empty<IdentifierAttribute>()).Concat(f.Shape?.Identifiers() ?? []))
            .Concat(Items?.Identifiers() ?? []);

    /// <summary>
    /// Returns whether a type's content is unknown until run time (<c>object</c>, <c>JsonElement</c>,
    /// <c>JsonDocument</c>, <c>JsonNode</c>), so no rule could be checked against it.
    /// </summary>
    /// <param name="type">Type.</param>
    /// <returns><c>true</c> for an opaque type.</returns>
    public static bool IsOpaque(Type type)
    {
        var actual = Nullable.GetUnderlyingType(type) ?? type;
        return actual == typeof(object) || actual == typeof(JsonElement) || actual == typeof(JsonDocument) || typeof(JsonNode).IsAssignableFrom(actual);
    }

    /// <summary>
    /// Builds the shape of a type, or <c>null</c> for a type without properties. A type whose serialized members are
    /// not all known from its declaration fails: an opaque value, extension data, or a polymorphic type, since
    /// projection and de-identification could not see what it carries (MS-04, GR-07).
    /// </summary>
    private static ResultShape? Build(Type type, JsonSerializerOptions options, int depth)
    {
        if (depth > MaxDepth) throw new InvalidOperationException($"Result type '{type.Name}' nests deeper than {MaxDepth} levels.");
        if (IsOpaque(type)) throw new InvalidOperationException($"'{type.Name}' in the result is opaque to projection; use a record type, so every property's rules are known (MS-04).");
        var info = options.GetTypeInfo(type);
        if (info.PolymorphismOptions is not null) throw new InvalidOperationException($"'{type.Name}' in the result is polymorphic; projection cannot know the rules of a derived type (MS-04).");
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary when info.ElementType is { } element:
                return Build(element, options, depth + 1) is { } items ? new ResultShape(new Dictionary<string, ShapeField>(), items) : null;
            case JsonTypeInfoKind.Object:
                if (info.Properties.FirstOrDefault(p => p.IsExtensionData) is { } extension)
                    throw new InvalidOperationException($"'{type.Name}.{extension.Name}' is [JsonExtensionData]; projection cannot know what it carries (MS-04).");
                var fields = info.Properties.ToDictionary(
                    p => p.Name,
                    p => new ShapeField(Rule<VisibleToAttribute>(p), Build(p.PropertyType, options, depth + 1), Rule<IdentifierAttribute>(p)),
                    StringComparer.Ordinal);
                return new ResultShape(fields, null);
            default:
                return null;
        }
    }

    /// <summary>
    /// Reads one of a property's rules.
    /// </summary>
    private static T? Rule<T>(JsonPropertyInfo property)
        where T : Attribute =>
        (property.AttributeProvider as MemberInfo)?.GetCustomAttribute<T>();
}

/// <summary>
/// One property of a result shape.
/// </summary>
/// <param name="Visibility">Who may see it; <c>null</c> for every granted persona.</param>
/// <param name="Shape">Rules of its value, when it is an object or a collection.</param>
/// <param name="Identifier">Its identifier rule, when it identifies a person (GR-07).</param>
public sealed record ShapeField(VisibleToAttribute? Visibility, ResultShape? Shape, IdentifierAttribute? Identifier = null)
{
    /// <summary>Whether some callers do not receive it.</summary>
    public bool IsWithheld => Visibility is not null || Identifier is not null;
}
