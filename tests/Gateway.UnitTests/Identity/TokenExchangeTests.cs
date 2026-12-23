using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.Core.Errors;
using Gateway.Identity.Exchange;
using Gateway.TestSupport;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Token exchange (3.13, 3.14): RFC 8693 and Entra on-behalf-of requests, fail-closed error handling, and the
/// in-process cache's reuse, single-flight, bounds and eviction.
/// </summary>
public sealed class TokenExchangeTests
{
    private const string Endpoint = "https://idp.test/token";
    private static readonly TokenExchangeRequest Request = new("subject-token", "actor-token", "api://claims-mcp", "claims_lookup.read");

    private readonly StubHttpHandler _idp = new();
    private readonly ManualClock _clock = new();

    /// <summary>RFC 8693: subject token, audience and scope sent; the actor token only when delegation is enabled.</summary>
    /// <param name="sendActor">Whether to send the actor token.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rfc8693_SendsExchangeGrant(bool sendActor)
    {
        var form = CaptureForm();
        var client = new Rfc8693TokenExchangeClient(Options(o => o.SendActorToken = sendActor), new HttpClient(_idp), _clock);

        var token = await client.ExchangeAsync(Request, CancellationToken.None);

        Assert.Equal("exchanged", token.AccessToken);
        Assert.Equal("urn:ietf:params:oauth:grant-type:token-exchange", form["grant_type"]);
        Assert.Equal(("subject-token", "api://claims-mcp", "claims_lookup.read"), (form["subject_token"], form["audience"], form["scope"]));
        Assert.Equal(sendActor, form.ContainsKey("actor_token"));
        Assert.Equal("gateway-secret", form["client_secret"]);
    }

    /// <summary>Entra on-behalf-of: the subject token is the assertion and the scope names the server application.</summary>
    [Fact]
    public async Task EntraObo_SendsOnBehalfOfGrant()
    {
        var form = CaptureForm();
        var client = new EntraOnBehalfOfClient(Options(_ => { }), new HttpClient(_idp), _clock);

        await client.ExchangeAsync(Request, CancellationToken.None);

        Assert.Equal(("urn:ietf:params:oauth:grant-type:jwt-bearer", "subject-token", "on_behalf_of"), (form["grant_type"], form["assertion"], form["requested_token_use"]));
        Assert.Equal("api://claims-mcp/claims_lookup.read", form["scope"]);
    }

    /// <summary>A refused or unreachable exchange is a 503 that never echoes the IdP's response.</summary>
    /// <param name="down">Whether the IdP is unreachable (otherwise it refuses).</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failures_FailClosedWithoutEchoingResponse(bool down)
    {
        _idp.Handle(Endpoint, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":"invalid_grant","error_description":"token subject-token is bad"}""", Encoding.UTF8, "application/json"),
        }));
        _idp.Down = down;
        var client = new Rfc8693TokenExchangeClient(Options(_ => { }), new HttpClient(_idp), _clock);

        var rejection = await Assert.ThrowsAsync<GatewayRejection>(() => client.ExchangeAsync(Request, CancellationToken.None));

        Assert.Equal((503, GatewayReasons.CredentialExchangeFailed), (rejection.HttpStatus, rejection.Reason));
        Assert.DoesNotContain("subject-token", rejection.Message);
    }

    /// <summary>Insecure or incomplete client settings fail startup.</summary>
    [Fact]
    public void Options_AreValidated()
    {
        Assert.Throws<InvalidOperationException>(() => Options(o => o.TokenEndpoint = "http://idp.test/token").Validate());
        Assert.Throws<InvalidOperationException>(() => Options(o => o.ClientAssertionFile = "/var/run/token").Validate());
        Assert.Throws<InvalidOperationException>(() => Options(o => o.Type = "magic").Validate());
        Assert.Throws<InvalidOperationException>(() => new TokenExchangeOptions { MaxCacheTtl = TimeSpan.FromHours(1) }.Validate());
    }

    /// <summary>A second call reuses the token; concurrent misses share one exchange.</summary>
    [Fact]
    public async Task Cache_ReusesAndSingleFlights()
    {
        var cache = Cache();
        var exchanges = 0;
        var gate = new TaskCompletionSource();
        Func<Task<ExchangedToken>> exchange = async () =>
        {
            Interlocked.Increment(ref exchanges);
            await gate.Task;
            return new ExchangedToken("t", _clock.GetUtcNow().AddMinutes(10));
        };

        var concurrent = Enumerable.Range(0, 10).Select(_ => cache.GetOrExchangeAsync("k", Guid.Empty, _clock.GetUtcNow().AddHours(1), exchange)).ToList();
        gate.SetResult();
        await Task.WhenAll(concurrent);
        await cache.GetOrExchangeAsync("k", Guid.Empty, _clock.GetUtcNow().AddHours(1), exchange);

        Assert.Equal(1, exchanges);
    }

    /// <summary>Reuse ends at the earliest of: token expiry minus skew, subject expiry, maximum TTL.</summary>
    /// <param name="tokenMinutes">Exchanged token lifetime.</param>
    /// <param name="subjectMinutes">Subject token lifetime.</param>
    /// <param name="reusableSeconds">Expected reuse window.</param>
    [Theory]
    [InlineData(60, 60, 300)]
    [InlineData(2, 60, 90)]
    [InlineData(60, 3, 180)]
    public async Task Cache_RespectsAllBounds(int tokenMinutes, int subjectMinutes, int reusableSeconds)
    {
        var cache = Cache();
        var exchanges = 0;
        var notAfter = _clock.GetUtcNow().AddMinutes(subjectMinutes);
        Task<ExchangedToken> Exchange()
        {
            exchanges++;
            return Task.FromResult(new ExchangedToken("t", _clock.GetUtcNow().AddMinutes(tokenMinutes)));
        }

        await cache.GetOrExchangeAsync("k", Guid.Empty, notAfter, Exchange);
        _clock.Advance(TimeSpan.FromSeconds(reusableSeconds - 1));
        await cache.GetOrExchangeAsync("k", Guid.Empty, notAfter, Exchange);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await cache.GetOrExchangeAsync("k", Guid.Empty, notAfter, Exchange);

        Assert.Equal(2, exchanges);
    }

    /// <summary>Failures are not cached; eviction by agent and disabling the cache both force a new exchange.</summary>
    [Fact]
    public async Task Cache_DoesNotKeepFailuresAndEvictsByAgent()
    {
        var cache = Cache();
        var agent = Guid.NewGuid();
        var notAfter = _clock.GetUtcNow().AddHours(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrExchangeAsync("k", agent, notAfter, () => throw new InvalidOperationException()));
        await cache.GetOrExchangeAsync("k", agent, notAfter, () => Task.FromResult(new ExchangedToken("t", notAfter)));
        await cache.GetOrExchangeAsync("other", Guid.NewGuid(), notAfter, () => Task.FromResult(new ExchangedToken("t", notAfter)));

        cache.EvictAgent(agent);

        Assert.Equal(1, cache.Count);
        var disabled = Cache(TimeSpan.Zero);
        await disabled.GetOrExchangeAsync("k", agent, notAfter, () => Task.FromResult(new ExchangedToken("t", notAfter)));
        Assert.Equal(0, disabled.Count);
    }

    /// <summary>
    /// Serves a token response and returns the captured form fields.
    /// </summary>
    private Dictionary<string, string> CaptureForm()
    {
        var form = new Dictionary<string, string>();
        _idp.Handle(Endpoint, async request =>
        {
            foreach (var pair in (await request.Content!.ReadAsStringAsync()).Split('&').Select(p => p.Split('=')))
            {
                form[WebUtility.UrlDecode(pair[0])] = WebUtility.UrlDecode(pair[1]);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(new JsonObject { ["access_token"] = "exchanged", ["expires_in"] = 300, ["token_type"] = "Bearer" }.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        });
        return form;
    }

    /// <summary>
    /// Client options with a change applied.
    /// </summary>
    private static TokenExchangeClientOptions Options(Action<TokenExchangeClientOptions> change)
    {
        var options = new TokenExchangeClientOptions { SubjectProviderId = "humans", TokenEndpoint = Endpoint, ClientId = "mcp-gateway", ClientSecret = "gateway-secret" };
        change(options);
        return options;
    }

    /// <summary>
    /// A cache with the given maximum TTL.
    /// </summary>
    private ExchangedTokenCache Cache(TimeSpan? maxTtl = null) =>
        new(Microsoft.Extensions.Options.Options.Create(new TokenExchangeOptions { MaxCacheTtl = maxTtl ?? TimeSpan.FromMinutes(5) }), _clock);
}
