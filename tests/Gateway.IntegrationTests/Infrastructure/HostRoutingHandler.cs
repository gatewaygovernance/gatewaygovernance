using System.Collections.Concurrent;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Sends each backend request to the in-process test server registered for the request's host, so one gateway can fan
/// out to several test MCP servers. Unknown hosts fail like an unreachable network.
/// </summary>
public sealed class HostRoutingHandler : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, HttpMessageInvoker> _hosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Routes a host to a backend.
    /// </summary>
    /// <param name="host">Host name (from the catalog endpoint).</param>
    /// <param name="backend">Backend.</param>
    public void Map(string host, TestBackend backend) => Map(host, backend.CreateHandler());

    /// <summary>
    /// Routes a host to a raw HTTP handler (a backend that sends what an SDK-built server would not).
    /// </summary>
    /// <param name="host">Host name (from the catalog endpoint).</param>
    /// <param name="handler">Handler.</param>
    public void Map(string host, HttpMessageHandler handler) => _hosts[host] = new HttpMessageInvoker(handler);

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _hosts.TryGetValue(request.RequestUri!.Host, out var invoker)
            ? invoker.SendAsync(request, cancellationToken)
            : throw new HttpRequestException($"No test backend for {request.RequestUri.Host}.");
}
