using System.Text.Json;
using System.Text.Json.Serialization;

namespace Platform.Security.Data;

/// <summary>
/// A value that may be regulated data (PHI, cardholder data, personal data) inside connector or agent code (MS-12,
/// AR-03). Its text form is always <c>[REDACTED]</c>, so it cannot reach a log message, an exception message or a span
/// through string formatting; serializing it writes the value itself. Use it for upstream models, prompts, tool results
/// and intermediate values. Connector result types stay plain records, so their output schema stays exact; they are
/// projected per persona instead (MS-04).
/// </summary>
/// <typeparam name="T">Underlying type.</typeparam>
/// <param name="Value">The value.</param>
[JsonConverter(typeof(SensitiveJsonConverterFactory))]
public readonly record struct Sensitive<T>(T Value)
{
    /// <summary>Text shown instead of the value.</summary>
    public const string Redacted = "[REDACTED]";

    /// <summary>
    /// Wraps a value.
    /// </summary>
    /// <param name="value">Value.</param>
    public static implicit operator Sensitive<T>(T value) => new(value);

    /// <inheritdoc />
    public override string ToString() => Redacted;

    /// <summary>
    /// Keeps the value out of compiler-generated record printing.
    /// </summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append(Redacted);
        return true;
    }
}

/// <summary>
/// Serializes <see cref="Sensitive{T}"/> as its value.
/// </summary>
public sealed class SensitiveJsonConverterFactory : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Sensitive<>);

    /// <inheritdoc />
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(SensitiveJsonConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;

    /// <summary>
    /// Converter for one underlying type.
    /// </summary>
    private sealed class SensitiveJsonConverter<T> : JsonConverter<Sensitive<T>>
    {
        /// <inheritdoc />
        public override Sensitive<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(JsonSerializer.Deserialize<T>(ref reader, options)!);

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, Sensitive<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Value, options);
    }
}
