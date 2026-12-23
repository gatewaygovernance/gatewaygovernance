using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// JSON settings matching the API's wire format (camelCase, kebab-case enums) and response helpers.
/// </summary>
public static class TestJson
{
    /// <summary>Serializer options matching the API.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    /// <summary>
    /// Reads a JSON response body using <see cref="Options"/>.
    /// </summary>
    /// <typeparam name="T">Body type.</typeparam>
    /// <param name="response">HTTP response.</param>
    /// <returns>The deserialized body.</returns>
    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Options))!;

    /// <summary>
    /// Returns the violation codes from a 422 problem response.
    /// </summary>
    /// <param name="response">HTTP response.</param>
    /// <returns>Violation codes.</returns>
    public static async Task<IReadOnlyList<string>> ViolationCodesAsync(this HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("violations", out var violations)
            ? violations.EnumerateArray().Select(v => v.GetProperty("code").GetString()!).ToList()
            : [];
    }
}
