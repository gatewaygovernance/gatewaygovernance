using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;

namespace LlmGateway.Providers;

/// <summary>
/// HTTP plumbing shared by the adapters: the request with the binding's credential and query, the timeout, and the
/// mapping of failures to <see cref="UpstreamFailure"/> classes. A provider is a third party, so it receives only the
/// <c>traceparent</c> of the gateway's span: never <c>tracestate</c> or <c>baggage</c>, which carry other parties' data.
/// </summary>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="secrets">Mounted provider credentials.</param>
/// <param name="tokens">Entra tokens for bindings that authenticate with the gateway's identity.</param>
public sealed class ProviderHttp(IHttpClientFactory httpClients, ProviderSecrets secrets, ProviderTokens tokens)
{
    /// <summary>Named HTTP client for providers.</summary>
    public const string ClientName = "llm-providers";

    /// <summary>
    /// Creates the providers' primary handler. Redirects are not followed, so the binding's credential is never sent on
    /// to another host (a redirect is a refusal), and the handler adds no trace headers of its own.
    /// </summary>
    /// <returns>The handler.</returns>
    public static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, ActivityHeadersPropagator = null };

    /// <summary>
    /// Sends a JSON request to the binding and returns the successful response; failures throw.
    /// </summary>
    /// <param name="binding">Binding.</param>
    /// <param name="path">Path below the endpoint.</param>
    /// <param name="body">JSON body.</param>
    /// <param name="stream">Whether the response is streamed (headers returned before the body is read).</param>
    /// <param name="extraHeaders">Adapter-specific headers.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response; the caller disposes it.</returns>
    /// <exception cref="UpstreamException">When the provider is unreachable, slow, or answers with an error status.</exception>
    public async Task<HttpResponseMessage> SendAsync(
        ProviderBinding binding,
        string path,
        JsonObject body,
        bool stream,
        IReadOnlyDictionary<string, string>? extraHeaders,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(binding, path)) { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
        if (Activity.Current is { IdFormat: ActivityIdFormat.W3C, Id: { } traceParent }) request.Headers.TryAddWithoutValidation("traceparent", traceParent);
        if (binding.Credential is { Scope: { } scope } entra)
        {
            request.Headers.TryAddWithoutValidation(entra.Header, $"Bearer {await tokens.GetAsync(scope, cancellationToken)}");
        }
        else if (binding.Credential is { SecretRef: { } secretRef } credential)
        {
            var secret = secrets.Get(secretRef);
            var value = string.IsNullOrEmpty(credential.Scheme) ? secret : $"{credential.Scheme} {secret}";
            request.Headers.TryAddWithoutValidation(credential.Header, value);
        }

        foreach (var (name, value) in extraHeaders ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(name, value);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(stream ? "text/event-stream" : "application/json"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(binding.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await httpClients.CreateClient(ClientName).SendAsync(
                request, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpstreamException(UpstreamFailure.Timeout, $"Binding {binding.Name} timed out.", inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UpstreamException(UpstreamFailure.Unavailable, $"Binding {binding.Name} is unreachable.", inner: ex);
        }

        if (response.IsSuccessStatusCode) return response;

        var status = (int)response.StatusCode;
        response.Dispose();
        var failure = response.StatusCode == HttpStatusCode.TooManyRequests || status >= 500 ? UpstreamFailure.Unavailable : UpstreamFailure.Refused;
        throw new UpstreamException(failure, $"Binding {binding.Name} answered {status}.", status);
    }

    /// <summary>
    /// Builds the call URL from the endpoint, path and the binding's query parameters.
    /// </summary>
    private static Uri Url(ProviderBinding binding, string path)
    {
        var url = binding.Endpoint.TrimEnd('/') + "/" + path.TrimStart('/');
        if (binding.Query.Count > 0)
        {
            url += (url.Contains('?', StringComparison.Ordinal) ? "&" : "?")
                   + string.Join('&', binding.Query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        }

        return new Uri(url);
    }
}
