using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Registry.ConfigApplier;

/// <summary>
/// Minimal typed client for the registry endpoints the applier uses. Every non-success response becomes an
/// exception carrying the problem body, so the pipeline fails loudly.
/// </summary>
internal sealed class RegistryClient : IDisposable
{
    /// <summary>JSON settings matching the registry wire format.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private readonly HttpClient _http;

    /// <summary>
    /// Creates a client for the given registry with the pipeline token.
    /// </summary>
    /// <param name="options">Applier options.</param>
    public RegistryClient(ApplierOptions options)
    {
        _http = new HttpClient { BaseAddress = options.RegistryUrl, Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
    }

    /// <summary>
    /// GETs a resource, returning <c>default</c> on 404.
    /// </summary>
    /// <typeparam name="T">Response type.</typeparam>
    /// <param name="path">Relative path.</param>
    /// <returns>The resource, or default.</returns>
    public async Task<T?> GetAsync<T>(string path)
    {
        var response = await _http.GetAsync(path);
        if (response.StatusCode == HttpStatusCode.NotFound) return default;
        return await ReadAsync<T>(response, "GET", path);
    }

    /// <summary>
    /// Sends a JSON body and returns the deserialized response.
    /// </summary>
    /// <typeparam name="T">Response type.</typeparam>
    /// <param name="method">HTTP method.</param>
    /// <param name="path">Relative path.</param>
    /// <param name="body">Request body, if any.</param>
    /// <returns>The response.</returns>
    public async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: Json),
        };
        var response = await _http.SendAsync(request);
        return (await ReadAsync<T>(response, method.Method, path))!;
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <summary>
    /// Ensures success and deserializes the body.
    /// </summary>
    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, string method, string path)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"{method} {path} failed with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }

        return await response.Content.ReadFromJsonAsync<T>(Json);
    }
}
