using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LlmGateway.IntegrationTests.Infrastructure;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// What a call carries to a third-party provider beyond its body: the trace continues through <c>traceparent</c>, while
/// the caller's <c>tracestate</c> and <c>baggage</c> stay behind.
/// </summary>
public sealed class ProviderEgressTests
{
    private const string Key = "mcpk_egress_0123456789";
    private const string TraceId = "0af7651916cd43dd8448eb211c80319c";

    /// <summary>The provider receives the trace id in <c>traceparent</c>, and neither inbound <c>tracestate</c> nor <c>baggage</c>.</summary>
    [Fact]
    public async Task Providers_ReceiveOnlyTheTraceParent()
    {
        using var gateway = new LlmGatewayFactory();
        gateway.Registry.Register(LlmTestAgents.Agent("spn-egress"), [LlmTestAgents.ChatModel], Key);
        var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions") { Content = JsonContent.Create(LlmTestAgents.Chat()) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        request.Headers.Add("traceparent", $"00-{TraceId}-b7ad6b7169203331-01");
        request.Headers.Add("tracestate", "vendor=member-12345");
        request.Headers.Add("baggage", "member.id=XJ1234567");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var upstream = Assert.Single(gateway.Models.Received).Request.Headers;
        Assert.StartsWith($"00-{TraceId}-", Assert.Single(upstream.GetValues("traceparent")), StringComparison.Ordinal);
        Assert.False(upstream.Contains("tracestate"));
        Assert.False(upstream.Contains("baggage"));
        Assert.False(upstream.Contains("Correlation-Context"));
    }
}
