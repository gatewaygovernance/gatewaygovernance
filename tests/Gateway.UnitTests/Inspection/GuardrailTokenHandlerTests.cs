using System.Net;
using Azure.Core;
using Gateway.Inspection;
using Gateway.Inspection.Hooks;
using Microsoft.Extensions.Options;

namespace Gateway.UnitTests.Inspection;

/// <summary>
/// Guardrail calls carry the gateway's workload token for the configured scope, and a token that cannot be obtained
/// fails the call as an unavailable guardrail rather than sending it unauthenticated.
/// </summary>
public sealed class GuardrailTokenHandlerTests
{
    /// <summary>The bearer token is requested for the configured scope and sent.</summary>
    [Fact]
    public async Task Calls_CarryTheWorkloadToken()
    {
        var credential = new FakeCredential();
        var inner = new Recorder();
        using var client = Client(credential, inner);

        await client.PostAsync("https://guardrail.test/inspect", new StringContent("{}"));

        Assert.Equal(("Bearer", "token-1"), (inner.Authorization?.Scheme, inner.Authorization?.Parameter));
        Assert.Equal(["api://mcp-guardrail/.default"], credential.Scopes);
    }

    /// <summary>A credential failure surfaces as an HTTP failure, which the hook reports as guardrail-unavailable.</summary>
    [Fact]
    public async Task CredentialFailures_FailTheCall()
    {
        var inner = new Recorder();
        using var client = Client(new FakeCredential { Fails = true }, inner);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync("https://guardrail.test/inspect", new StringContent("{}")));
        Assert.False(inner.Called);
    }

    private static HttpClient Client(TokenCredential credential, HttpMessageHandler inner)
    {
        var options = Options.Create(new InspectionOptions { Guardrail = new GuardrailOptions { Endpoint = "https://guardrail.test/inspect", Scope = "api://mcp-guardrail/.default" } });
        return new HttpClient(new GuardrailTokenHandler(options, credential) { InnerHandler = inner });
    }

    private sealed class FakeCredential : TokenCredential
    {
        public bool Fails { get; init; }

        public string[] Scopes { get; private set; } = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            GetTokenAsync(requestContext, cancellationToken).AsTask().GetAwaiter().GetResult();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            if (Fails) throw new InvalidOperationException("no identity");
            Scopes = requestContext.Scopes;
            return ValueTask.FromResult(new AccessToken("token-1", DateTimeOffset.UtcNow.AddMinutes(5)));
        }
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public bool Called { get; private set; }

        public System.Net.Http.Headers.AuthenticationHeaderValue? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (Called, Authorization) = (true, request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
