using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// A raw backend for replies an SDK-built server would never send: discovery, initialization and listing are answered
/// like <see cref="InstantBackendHandler"/> (so pinned manifests verify), and every <c>tools/call</c> gets the scripted
/// JSON-RPC <c>result</c> or <c>error</c> member.
/// </summary>
/// <param name="reply">Builds the reply member (<c>{"result": …}</c> or <c>{"error": …}</c>) for a call's params.</param>
public sealed class ScriptedBackendHandler(Func<JsonNode?, CancellationToken, Task<JsonObject>> reply) : DelegatingHandler(new InstantBackendHandler())
{
    /// <summary>Host the handler is mapped to.</summary>
    public const string Host = "scripted-mcp.test";

    /// <summary>Endpoint to register in the catalog.</summary>
    public const string Endpoint = $"https://{Host}/mcp";

    /// <summary>
    /// Creates a handler with an immediate reply.
    /// </summary>
    /// <param name="reply">Builds the reply member for a call's params.</param>
    public ScriptedBackendHandler(Func<JsonNode?, JsonObject> reply)
        : this((parameters, _) => Task.FromResult(reply(parameters)))
    {
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var message = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
        if (message["method"]?.ToString() != "tools/call") return await base.SendAsync(request, cancellationToken);

        var body = await reply(message["params"], cancellationToken);
        body["jsonrpc"] = "2.0";
        body["id"] = message["id"]?.DeepClone();
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
