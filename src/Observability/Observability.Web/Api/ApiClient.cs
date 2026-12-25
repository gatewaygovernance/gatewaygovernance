using System.Net;
using System.Text.Json;

namespace Observability.Web.Api;

/// <summary>
/// Calls one JSON API for the pages: a refused or failed call becomes an <see cref="ApiResult{T}"/> with a message, never
/// an exception on the page.
/// </summary>
/// <param name="http">Client with the API's base address.</param>
/// <param name="name">What messages call the API.</param>
/// <param name="json">The API's JSON conventions.</param>
public abstract class ApiClient(HttpClient http, string name, JsonSerializerOptions json)
{
    /// <summary>Longest message from the API shown on a page.</summary>
    public const int MaxProblem = 300;

    /// <summary>Reads a resource.</summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="path">Path and query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    protected Task<ApiResult<T>> GetAsync<T>(string path, CancellationToken cancellationToken) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);

    /// <summary>Posts a body.</summary>
    /// <typeparam name="T">Value type.</typeparam>
    /// <param name="path">Path.</param>
    /// <param name="body">Body.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    protected Task<ApiResult<T>> PostAsync<T>(string path, object body, CancellationToken cancellationToken) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: json) }, cancellationToken);

    /// <summary>
    /// Sends a call; a failure to reach the API is a 502 with a message.
    /// </summary>
    private async Task<ApiResult<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using (request)
            using (var response = await http.SendAsync(request, cancellationToken))
            {
                if (response.IsSuccessStatusCode)
                    return new ApiResult<T>(response.StatusCode, await response.Content.ReadFromJsonAsync<T>(json, cancellationToken));
                return new ApiResult<T>(response.StatusCode, default,
                    Problem(await response.Content.ReadAsStringAsync(cancellationToken)) ?? $"The {name} answered {(int)response.StatusCode}.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new ApiResult<T>(HttpStatusCode.BadGateway, default, $"The {name} is unavailable.");
        }
    }

    /// <summary>
    /// The API's message: a JSON string, the title of problem details, or the body as text; shortened.
    /// </summary>
    private static string? Problem(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var text = body;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("title", out var title)) root = title;
            if (root.ValueKind == JsonValueKind.String) text = root.GetString() ?? body;
        }
        catch (JsonException)
        {
            // Plain text: shown as it is.
        }

        return text.Length > MaxProblem ? text[..MaxProblem] : text;
    }
}
