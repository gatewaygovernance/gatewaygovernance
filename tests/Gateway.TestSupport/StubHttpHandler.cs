using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Gateway.TestSupport;

/// <summary>
/// HTTP handler serving canned documents (IdP discovery, JWKS, SAML metadata) and scripted endpoints (token exchange) by
/// URL. Unknown URLs return 404, or go to <see cref="Fallback"/> when set. The whole handler, or individual URL prefixes,
/// can be switched to "down" to simulate an unreachable IdP.
/// </summary>
public sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, (string Body, string MediaType)> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Func<HttpRequestMessage, Task<HttpResponseMessage>>> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _downPrefixes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When set, every request fails as if the network were down.</summary>
    public bool Down { get; set; }

    /// <summary>Real handler for URLs not stubbed here (e.g. a Keycloak container), or <c>null</c> for 404.</summary>
    public HttpMessageHandler? Fallback { get; set; }

    /// <summary>
    /// Serves a JSON document at a URL.
    /// </summary>
    /// <param name="url">Absolute URL.</param>
    /// <param name="document">Document.</param>
    public void Add(string url, JsonNode document) => _documents[url] = (document.ToJsonString(), "application/json");

    /// <summary>
    /// Serves a text document (e.g. SAML metadata XML) at a URL.
    /// </summary>
    /// <param name="url">Absolute URL.</param>
    /// <param name="body">Body.</param>
    /// <param name="mediaType">Content type.</param>
    public void AddText(string url, string body, string mediaType) => _documents[url] = (body, mediaType);

    /// <summary>
    /// Routes a URL to a scripted endpoint.
    /// </summary>
    /// <param name="url">Absolute URL.</param>
    /// <param name="endpoint">Endpoint implementation.</param>
    public void Handle(string url, Func<HttpRequestMessage, Task<HttpResponseMessage>> endpoint) => _endpoints[url] = endpoint;

    /// <summary>
    /// Makes every URL starting with a prefix fail (or recover).
    /// </summary>
    /// <param name="prefix">URL prefix (e.g. an issuer).</param>
    /// <param name="down">Whether the prefix is unreachable.</param>
    public void SetDown(string prefix, bool down = true)
    {
        if (down) _downPrefixes[prefix] = true;
        else _downPrefixes.TryRemove(prefix, out _);
    }

    /// <summary>
    /// Returns how many requests a URL has received.
    /// </summary>
    /// <param name="url">Absolute URL.</param>
    /// <returns>Request count.</returns>
    public int Hits(string url) => _hits.GetValueOrDefault(url);

    /// <summary>
    /// Returns the canned document, scripted response, fallback response, 404, or a network failure.
    /// </summary>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response.</returns>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        _hits.AddOrUpdate(url, 1, (_, count) => count + 1);
        if (Down || _downPrefixes.Keys.Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            throw new HttpRequestException("Simulated network failure.");
        }

        if (_endpoints.TryGetValue(url, out var endpoint)) return await endpoint(request);
        if (_documents.TryGetValue(url, out var document))
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(document.Body, Encoding.UTF8, document.MediaType) };
        }

        return Fallback is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : await new HttpMessageInvoker(Fallback, disposeHandler: false).SendAsync(request, cancellationToken);
    }
}
