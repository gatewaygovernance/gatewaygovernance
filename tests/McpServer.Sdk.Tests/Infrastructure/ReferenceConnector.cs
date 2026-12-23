using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using McpServer.Sdk.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Platform.Audit;

namespace McpServer.Sdk.Tests.Infrastructure;

/// <summary>
/// The scaffold's reference connector under test, with a stub claims system that can fail, and helpers for raw
/// JSON-RPC requests (for refusals, which the guard answers before the MCP handler).
/// </summary>
public sealed class ReferenceConnector : ConnectorTestHost<Program>
{
    /// <summary>Internal persona.</summary>
    public const string Staff = "pharmacy_user";

    /// <summary>External persona.</summary>
    public const string Member = "member";

    /// <summary>The claims system's reply status.</summary>
    public HttpStatusCode ClaimsStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>
    /// Grants both personas every tool.
    /// </summary>
    /// <returns>The policy.</returns>
    public Platform.Policy.EffectivePolicyDto GrantBoth() =>
        Contract(new Dictionary<string, string> { [Staff] = "internal", [Member] = "external" });

    /// <summary>
    /// Sends one raw JSON-RPC request with the given headers.
    /// </summary>
    /// <param name="method">MCP method.</param>
    /// <param name="parameters">Parameters.</param>
    /// <param name="headers">Headers.</param>
    /// <param name="path">Request path (defaults to the configured MCP path).</param>
    /// <returns>The status and body.</returns>
    public async Task<(HttpStatusCode Status, JsonNode? Body, HttpResponseHeaders Headers)> SendAsync(string method, JsonObject? parameters, IDictionary<string, string> headers, string? path = null)
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path ?? Options.Path)
        {
            Content = new StringContent(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = method, ["params"] = parameters }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonNode.Parse(text) : null, response.Headers);
    }

    /// <summary>
    /// Sends a raw <c>tools/call</c> as the gateway would under token exchange.
    /// </summary>
    /// <param name="token">Bearer token, or <c>null</c> for none.</param>
    /// <param name="principal">Agent principal header, or <c>null</c> for none.</param>
    /// <returns>The status and body.</returns>
    public Task<(HttpStatusCode Status, JsonNode? Body, HttpResponseHeaders Headers)> CallAsync(string? token, string? principal = AgentPrincipal)
    {
        var headers = new Dictionary<string, string>();
        if (token is not null) headers["Authorization"] = $"Bearer {token}";
        if (principal is not null) headers[Options.ActorHeader] = principal;
        return SendAsync("tools/call", new JsonObject { ["name"] = "claim_status", ["arguments"] = new JsonObject { ["claimId"] = "CLM00012345" } }, headers);
    }

    /// <summary>
    /// Waits for an audit event.
    /// </summary>
    /// <param name="match">Predicate.</param>
    /// <returns>The event.</returns>
    public async Task<AuditEvent> AuditEventAsync(Func<AuditEvent, bool> match)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (Audit.LastOrDefault(match) is { } found) return found;
            await Task.Delay(10);
        }

        throw new TimeoutException("No matching audit event was delivered.");
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<ClaimsStatusConnector.Upstream.ClaimsApi>().ConfigurePrimaryHttpMessageHandler(() => new ClaimsSystem(this));
            services.Configure<HttpStandardResilienceOptions>($"{nameof(ClaimsStatusConnector.Upstream.ClaimsApi)}-standard", options =>
            {
                options.Retry.MaxRetryAttempts = 1;
                options.Retry.Delay = TimeSpan.FromMilliseconds(1);
            });
        });
    }

    /// <summary>
    /// The stub claims system.
    /// </summary>
    /// <param name="host">The host (for the reply status).</param>
    private sealed class ClaimsSystem(ReferenceConnector host) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(host.ClaimsStatus != HttpStatusCode.OK
                ? new HttpResponseMessage(host.ClaimsStatus)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"claimId":"CLM00012345","status":"paid","amountBilled":42.10,"amountPaid":30.00,"adjudicatorNote":"Rx override approved","memberName":"Pat Member"}""",
                        Encoding.UTF8,
                        "application/json"),
                });
    }
}
