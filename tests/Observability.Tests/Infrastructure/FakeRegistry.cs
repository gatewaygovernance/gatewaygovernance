using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Observability.Web.Api;
using Platform.Testing;

namespace Observability.Tests.Infrastructure;

/// <summary>
/// A registry that answers reads from prepared responses, in the registry's own JSON, and records what it was asked. A
/// published path without a response answers an empty list; a path the registry's OpenAPI description lacks answers 404.
/// </summary>
public sealed class FakeRegistry : HttpMessageHandler
{
    private static readonly Lazy<Regex> Published = new(() =>
    {
        using var description = JsonDocument.Parse(File.ReadAllText(Path.Combine(OpenApiSnapshot.RepositoryRoot(), "docs", "api", "openapi", "registry.json")));
        var paths = description.RootElement.GetProperty("paths").EnumerateObject().Where(p => p.Value.TryGetProperty("get", out _));
        return new Regex($"^({string.Join('|', paths.Select(p => Regex.Replace(p.Name, "{[^}]+}", "[^/]+")))})/?$");
    });

    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _responses = new();

    /// <summary>Requests received: method, path and bearer token.</summary>
    public ConcurrentQueue<(HttpMethod Method, string Path, string? Token)> Requests { get; } = new();

    /// <summary>Answers a path with a body.</summary>
    public void Set(string path, object body) => _responses[path] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType(), options: RegistryClient.Json) };

    /// <summary>Answers a path with a failure.</summary>
    public void Fail(string path, HttpStatusCode status) => _responses[path] = () => new HttpResponseMessage(status);

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.Enqueue((request.Method, path, request.Headers.Authorization?.Parameter));
        if (!Published.Value.IsMatch(path)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        return Task.FromResult(_responses.TryGetValue(path, out var respond) ? respond() : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", null, "application/json") });
    }

    /// <summary>Shared by every client the host creates, so it outlives each of them.</summary>
    protected override void Dispose(bool disposing)
    {
    }
}
