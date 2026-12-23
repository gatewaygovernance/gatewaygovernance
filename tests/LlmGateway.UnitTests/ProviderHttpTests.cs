using System.Net;
using Azure.Core;
using LlmGateway.Pipeline.Providers;
using LlmGateway.Pipeline.Routing;
using LlmGateway.Providers;
using Microsoft.Extensions.Options;

namespace LlmGateway.UnitTests;

/// <summary>
/// The provider HTTP client: its handler and the credential it presents.
/// </summary>
public sealed class ProviderHttpTests
{
    private const string AzureAiScope = "https://cognitiveservices.azure.com/.default";
    private const string AzureEndpoint = "https://gg.openai.azure.com/openai/deployments/chat";

    /// <summary>The handler follows no redirect (the binding's credential must not reach another host) and adds no trace headers of its own.</summary>
    [Fact]
    public void Handler_FollowsNoRedirectAndAddsNoTraceHeaders()
    {
        using var handler = ProviderHttp.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.Null(handler.ActivityHeadersPropagator);
    }

    /// <summary>A token-authenticated binding asks only for an Azure AI scope and sends only to an Azure AI endpoint.</summary>
    [Fact]
    public void EntraBindings_AreLimitedToAzureAiScopesAndHosts()
    {
        var elsewhere = Binding("https://models.test/v1", AzureAiScope);
        var otherScope = Binding(AzureEndpoint, "https://management.azure.com/.default");
        var both = Binding(AzureEndpoint, AzureAiScope);
        both.Credential!.SecretRef = "key";
        var adapters = new HashSet<string> { "openai-compatible" };

        var error = Assert.Throws<InvalidOperationException>(() => new BindingCatalog([elsewhere, otherScope, both], adapters, false));

        Assert.Contains("Azure AI endpoint", error.Message, StringComparison.Ordinal);
        Assert.Contains("credential.scope must be one of", error.Message, StringComparison.Ordinal);
        Assert.Contains("both secretRef and scope", error.Message, StringComparison.Ordinal);
        _ = new BindingCatalog([Binding(AzureEndpoint, AzureAiScope)], adapters, false);
    }

    /// <summary>A token-authenticated binding sends the gateway's own token as a bearer credential.</summary>
    [Fact]
    public async Task EntraBindings_SendTheGatewayToken()
    {
        var upstream = new CapturingHandler();
        var credential = new StaticCredential();
        var secrets = new ProviderSecrets(Options.Create(new ProviderSecretOptions()), TimeProvider.System);
        var http = new ProviderHttp(new SingleClientFactory(upstream), secrets, new ProviderTokens(credential));

        using var response = await http.SendAsync(Binding(AzureEndpoint, AzureAiScope), "chat/completions", [], false, null, CancellationToken.None);

        Assert.Equal("Bearer workload-token", upstream.Authorization);
        Assert.Equal([AzureAiScope], credential.Scopes);
    }

    private static ProviderBinding Binding(string endpoint, string scope) => new()
    {
        Model = "m",
        Version = "v1",
        Region = "eastus2",
        Adapter = "openai-compatible",
        Endpoint = endpoint,
        UpstreamModel = "chat",
        Credential = new BindingCredential { Scope = scope },
    };

    /// <summary>
    /// A credential returning a fixed token.
    /// </summary>
    private sealed class StaticCredential : TokenCredential
    {
        /// <summary>Scopes requested.</summary>
        public List<string> Scopes { get; } = [];

        /// <inheritdoc />
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return new AccessToken("workload-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        /// <inheritdoc />
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// Records the Authorization header and answers 200.
    /// </summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        /// <summary>The header sent.</summary>
        public string? Authorization { get; private set; }

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    /// <summary>
    /// A factory returning clients over one handler.
    /// </summary>
    /// <param name="handler">Handler.</param>
    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        /// <inheritdoc />
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
