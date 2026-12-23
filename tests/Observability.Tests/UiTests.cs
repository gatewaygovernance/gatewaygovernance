using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Observability.Tests.Infrastructure;
using Observability.Web.Hosting;
using Observability.Web.Security;

namespace Observability.Tests;

/// <summary>
/// The control-plane UI over the API (CP-I05): workforce sign-in, role-based pages, security headers, anti-forgery,
/// and replay from a trace to the comparison view (OB-F15).
/// </summary>
public sealed class UiTests(UiTests.Fixture fixture) : IClassFixture<UiTests.Fixture>
{
    private const string Reader = "Observability.Reader";
    private const string Content = "Observability.ContentReader";

    private ObservabilityHost Api => fixture.Replay.Host;

    /// <summary>An anonymous visit starts an authorization code flow with PKCE at the workforce identity provider.</summary>
    [Fact]
    public async Task SignIn_IsAnAuthorizationCodeFlowWithPkce()
    {
        using var response = await fixture.SignIn.As(null).GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.StartsWith($"{ObservabilityHost.Issuer}/authorize", location.ToString(), StringComparison.Ordinal);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.False(string.IsNullOrEmpty(query["code_challenge"]));
        Assert.Equal(UiHost.ClientId, query["client_id"]);
        Assert.Contains(UiHost.ApiScope, query["scope"].ToString(), StringComparison.Ordinal);
        Assert.All(response.Headers.GetValues("Set-Cookie"), c => Assert.Contains("secure", c, StringComparison.OrdinalIgnoreCase));

        var cookie = fixture.SignIn.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        Assert.Equal(UiHosting.SessionCookie, cookie.Cookie.Name);
        Assert.StartsWith("__Host-", cookie.Cookie.Name, StringComparison.Ordinal);
        Assert.True(cookie.Cookie.HttpOnly);
        Assert.Equal(CookieSecurePolicy.Always, cookie.Cookie.SecurePolicy);
        Assert.Equal(SameSiteMode.Lax, cookie.Cookie.SameSite);
        var oidc = fixture.SignIn.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        Assert.True(oidc.SaveTokens);
        Assert.Equal("roles", oidc.TokenValidationParameters.RoleClaimType);

        Assert.Equal(HttpStatusCode.OK, (await fixture.SignIn.As(null).GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fixture.SignIn.As(null).GetAsync("/readyz")).StatusCode);
    }

    /// <summary>A session ends when its access token expires, so the next request signs in again.</summary>
    [Fact]
    public async Task Session_EndsWithItsAccessToken()
    {
        async Task<bool> Valid(DateTimeOffset expiresAt)
        {
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = "t" }, new AuthenticationToken { Name = "expires_at", Value = expiresAt.ToString("o") }]);
            using var scope = fixture.SignIn.Services.CreateScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            var scheme = new AuthenticationScheme(CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u")], "Cookies")), properties, scheme.Name);
            var context = new CookieValidatePrincipalContext(http, scheme, new CookieAuthenticationOptions(), ticket);
            await SessionLifetime.ValidateAsync(context);
            return context.Principal is not null;
        }

        Assert.True(await Valid(DateTimeOffset.UtcNow.AddMinutes(30)));
        Assert.False(await Valid(DateTimeOffset.UtcNow.AddSeconds(30)));
        Assert.False(await Valid(DateTimeOffset.UtcNow.AddMinutes(-5)));
    }

    /// <summary>A reader sees only the agents they sponsor, on pages that allow no script, framing or caching.</summary>
    [Fact]
    public async Task Pages_ShowTheReadersAgentsWithSecurityHeaders()
    {
        var mine = Api.Directory.Add("ui-mine-agent", Api.Directory.Person("ui-reader"));
        var other = Api.Directory.Add("ui-other-agent");

        using var response = await fixture.Ui.As("ui-reader", Reader).GetAsync("/");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"/agents/{mine.Id}", html);
        Assert.DoesNotContain(other.Id.ToString(), html);
        var csp = response.Get("Content-Security-Policy");
        Assert.Contains("default-src 'none'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.DoesNotContain("script-src", csp);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-store", response.CacheControl());
        Assert.Equal("nosniff", response.Get("X-Content-Type-Options"));
        Assert.Equal("no-referrer", response.Get("Referrer-Policy"));

        Assert.Equal(HttpStatusCode.OK, (await fixture.Ui.As("ui-reader", Reader).GetAsync($"/agents/{mine.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Ui.As("ui-reader", Reader).GetAsync($"/agents/{other.Id}")).StatusCode);
    }

    /// <summary>A signed-in user without a control-plane role is refused; the explanation page needs no role.</summary>
    [Fact]
    public async Task UsersWithoutARole_AreRefused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Ui.As("no-role").GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Ui.As("exporter-only", "Observability.Exporter").GetAsync("/traces")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fixture.Ui.As("no-role").GetAsync("/denied")).StatusCode);
    }

    /// <summary>A trace shows its span tree; the content link and page are for the content role only.</summary>
    [Fact]
    public async Task Trace_ShowsTheSpanTreeAndContentOnlyForTheContentRole()
    {
        var agent = Api.Directory.Add("ui-trace-agent", Api.Directory.Person("ui-viewer"));
        var trace = Otlp.TraceId();
        var root = Otlp.SpanId();
        await Api.IngestAsync(Otlp.Request(
            Otlp.Workload("claims-assistant", Otlp.Span(trace, "invoke_agent claims", Otlp.Agent("claims"), spanId: root)),
            Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(agent.Id, prompt: "Status?", completion: "Approved."), parent: root))));

        var html = await fixture.Ui.As("ui-viewer", Reader).GetStringAsync($"/traces/{trace}");
        Assert.Contains("invoke_agent claims", html);
        Assert.Contains("class=\"depth-1\">chat", html);
        Assert.DoesNotContain("captured content", html);
        Assert.Equal(HttpStatusCode.Forbidden, (await fixture.Ui.As("ui-viewer", Reader).GetAsync($"/traces/{trace}/content")).StatusCode);

        Assert.Contains("captured content", await fixture.Ui.As("ui-viewer", Reader, Content).GetStringAsync($"/traces/{trace}"));
        Assert.Contains("Approved.", await fixture.Ui.As("ui-viewer", Reader, Content).GetStringAsync($"/traces/{trace}/content"));
        await Api.AuditEventAsync(e => e.Operation == "content.view" && e.TraceId == trace && e.ActorId == "ui-viewer");

        var search = await fixture.Ui.As("ui-viewer", Reader).GetStringAsync($"/traces?agentId={agent.Id}&unknown=x");
        Assert.Contains($"/traces/{trace}", search);
    }

    /// <summary>Feedback is posted with the anti-forgery token and attributed to the signed-in user.</summary>
    [Fact]
    public async Task Feedback_NeedsTheAntiforgeryToken()
    {
        var agent = Api.Directory.Add("ui-feedback-agent", Api.Directory.Person("ui-rater"));
        var trace = Otlp.TraceId();
        await Api.IngestAsync(Otlp.Request(Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(agent.Id)))));
        var browser = fixture.Ui.As("ui-rater", Reader);
        var form = new Dictionary<string, string> { ["kind"] = "rating", ["rating"] = "2", ["comment"] = "Too slow" };

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync($"/traces/{trace}?handler=Feedback", new FormUrlEncodedContent(form))).StatusCode);

        form["__RequestVerificationToken"] = UiHost.Antiforgery(await browser.GetStringAsync($"/traces/{trace}"));
        using var posted = await browser.PostAsync($"/traces/{trace}?handler=Feedback", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.Equal($"/traces/{trace}?saved=feedback", posted.Headers.Location!.ToString());
        var feedback = Assert.Single((await Api.Store.TraceAsync(trace, CancellationToken.None))!.Feedback);
        Assert.Equal("ui-rater", feedback.Author);
        Assert.Equal(2, feedback.Rating);
    }

    /// <summary>Replaying one trace from its page opens the comparison view, linked back to the trace (OB-F15).</summary>
    [Fact]
    public async Task Replay_OpensTheComparisonView()
    {
        Api.Directory.Add("replay-agent", Api.Directory.Person("ui-sponsor"), id: ReplayTests.Fixture.AgentId);
        var trace = Otlp.TraceId();
        await Api.IngestAsync(Otlp.Request(
            Otlp.Platform("llm-gateway", Otlp.Span(trace, "chat", Otlp.Llm(ReplayTests.Fixture.AgentId, prompt: "Status of claim 4471?", completion: "Approved."))),
            Otlp.Platform("mcp-gateway", Otlp.Span(trace, "tools/call claims_lookup", Otlp.Tool(ReplayTests.Fixture.AgentId)))));
        var browser = fixture.Ui.As("ui-sponsor", Reader, Content, "Observability.Replayer");

        var page = await browser.GetStringAsync($"/traces/{trace}");
        Assert.Contains("prompt claims@4", page);
        using var posted = await browser.PostAsync($"/traces/{trace}?handler=Replay", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["target"] = "candidate",
            ["__RequestVerificationToken"] = UiHost.Antiforgery(page),
        }));

        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        var comparison = posted.Headers.Location!.ToString();
        Assert.StartsWith("/replays/", comparison, StringComparison.Ordinal);
        var html = await browser.GetStringAsync(comparison);
        Assert.Contains("Replay against prompt claims@4", html);
        Assert.Contains($"/traces/{trace}", html);
        Assert.Contains("claims@3", html);
        Assert.Contains("claims@4", html);
        Assert.Contains("Replayed answer", html);
        Assert.DoesNotContain("pat@example.com", html);
        Assert.Contains("/replays/", await browser.GetStringAsync($"/traces/{trace}"));
    }

    /// <summary>
    /// The API with a replay target and its stub agent, the UI over it with test sign-in, and the UI with real OIDC sign-in.
    /// </summary>
    /// <summary>The stack health page shows each source's latest scan, its state and its urgent findings.</summary>
    [Fact]
    public async Task StackHealth_ShowsTheLatestScan()
    {
        var source = $"ui-{Guid.NewGuid():N}"[..16];
        var finding = new Observability.Core.Health.HealthFinding("CVE-2026-4242", "high", "openssl", "3.0.1", "3.0.9", "fixable");
        var component = Observability.Core.Health.ScanConverters.Component("mcp-gateway", "image", "acr.test/mcp-gateway@sha256:1", [finding]);
        var report = new Observability.Core.Health.HealthReport(1, source, DateTimeOffset.UtcNow, "abc123", [component]);
        Assert.Equal(HttpStatusCode.Created, (await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(Api.As("scanner", "Observability.HealthReporter"), "/v1/health/reports", report)).StatusCode);

        var html = await fixture.Ui.As("ui-reader", Reader).GetStringAsync("/health");

        Assert.Contains(source, html, StringComparison.Ordinal);
        Assert.Contains("state-failing", html, StringComparison.Ordinal);
        Assert.Contains("CVE-2026-4242", html, StringComparison.Ordinal);
    }

    public sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Ui = new UiHost(Replay.Host);
            SignIn = new UiHost(Replay.Host, testSignIn: false);
        }

        public ReplayTests.Fixture Replay { get; } = new();

        public UiHost Ui { get; }

        public UiHost SignIn { get; }

        public void Dispose()
        {
            Ui.Dispose();
            SignIn.Dispose();
            Replay.Dispose();
        }
    }
}
