using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging.Abstractions;
using Observability.Tests.Infrastructure;
using Observability.Web.Hosting;
using Observability.Web.Security;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.Catalog;
using Registry.Contracts.Controls;
using Registry.Contracts.Models;
using Registry.Contracts.People;
using Registry.Contracts.Reports;
using Registry.Contracts.Themes;
using Registry.Contracts.Vendors;

namespace Observability.Tests;

/// <summary>
/// The control-plane UI's read-only registry pages, and the registry token they use.
/// </summary>
public sealed class RegistryUiTests(RegistryUiTests.Fixture fixture) : IClassFixture<RegistryUiTests.Fixture>
{
    private const string Reader = "Observability.Reader";
    private const string RegistryReader = "Registry.Reader";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly PersonResponse Sponsor = new(Guid.NewGuid(), "Dana Sponsor", "dana@example.test", null, "sub-dana", true);
    private static readonly ThemeResponse Theme = new(Guid.NewGuid(), "Claims", null, null);

    /// <summary>The inventory shows owners by name, never an email, and filters by text, state and tier.</summary>
    [Fact]
    public async Task Inventory_ShowsAndFiltersAgents()
    {
        var registry = Registry(out var ui, Agent("claims-agent", LifecycleState.Active, 3), Agent("search-agent", LifecycleState.Draft, 1));
        using var _ = ui;
        var browser = ui.As("reader", Reader, RegistryReader);

        var html = await browser.GetStringAsync("/registry");
        Assert.Contains("claims-agent", html, StringComparison.Ordinal);
        Assert.Contains("search-agent", html, StringComparison.Ordinal);
        Assert.Contains("Dana Sponsor", html, StringComparison.Ordinal);
        Assert.DoesNotContain("dana@example.test", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=", html, StringComparison.OrdinalIgnoreCase);

        foreach (var query in new[] { "q=CLAIMS", "state=Active", "tier=3" })
        {
            var filtered = await browser.GetStringAsync($"/registry?{query}");
            Assert.Contains("claims-agent", filtered, StringComparison.Ordinal);
            Assert.DoesNotContain("search-agent", filtered, StringComparison.Ordinal);
        }

        Assert.All(registry.Requests, r => Assert.Equal((HttpMethod.Get, "registry-token-of-reader"), (r.Method, r.Token)));
    }

    /// <summary>An agent's page shows the contract in force rather than a newer draft, and what the agent misses.</summary>
    [Fact]
    public async Task Agent_ShowsTheContractInForceAndItsBlockers()
    {
        var agent = Agent("claims-agent", LifecycleState.Active, 3);
        var registry = Registry(out var ui, agent);
        using var _ = ui;
        registry.Set($"/v1/agents/{agent.Id}/contracts", new[] { Contract(agent.Id, 2, ContractStatus.PendingReview, "new_tool"), Contract(agent.Id, 1, ContractStatus.Approved, "claims_lookup") });
        registry.Set($"/v1/agents/{agent.Id}/attestations", new[] { new AttestationResponse(Guid.NewGuid(), agent.Id, "federation", "spn-1", "sub-dana", "E", Now, Now.AddDays(9)), new AttestationResponse(Guid.NewGuid(), agent.Id, "federation", "spn-2", "sub-unknown", "E", Now, Now.AddDays(9)) });
        registry.Set("/v1/reports/completeness", new CompletenessReport(1, 0, [new AgentReadinessDto(agent.Id, agent.ExternalKey, agent.Name, "active", "active", [new BlockerDto("x", "The attestation has lapsed.")])]));

        var html = await ui.As("reader", Reader, RegistryReader).GetStringAsync($"/registry/agents/{agent.Id}");

        Assert.Contains("claims_lookup", html, StringComparison.Ordinal);
        Assert.DoesNotContain("new_tool", html, StringComparison.Ordinal);
        Assert.Contains("Waiting for review", html, StringComparison.Ordinal);
        Assert.Contains("The attestation has lapsed.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("sub-dana", html, StringComparison.Ordinal);
        Assert.Contains("sub-unknown", html, StringComparison.Ordinal);

        registry.Fail($"/v1/agents/{agent.Id}", HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NotFound, (await ui.As("reader", Reader, RegistryReader).GetAsync($"/registry/agents/{agent.Id}")).StatusCode);
    }

    /// <summary>The attention page lists open decisions and coming expiries, and leaves out what is decided or far off.</summary>
    [Fact]
    public async Task Attention_ListsDecisionsAndExpiries()
    {
        var agent = Agent("claims-agent", LifecycleState.Active, 3);
        var registry = Registry(out var ui, agent);
        using var _ = ui;
        registry.Set("/v1/contracts/pending", new[] { Contract(agent.Id, 2, ContractStatus.Reviewed, "claims_lookup") });
        registry.Set("/v1/control-exceptions", new[] { Exception("EXC-OPEN", "Requested", 90), Exception("EXC-SOON", "Approved", 10), Exception("EXC-LATER", "Approved", 200), Exception("EXC-NO", "Rejected", 10) });
        registry.Set("/v1/reports/expiring-agreements", new[] { new ExpiringAgreementDto(Guid.NewGuid(), "Model Vendor", "baa", DateOnly.FromDateTime(Now.UtcDateTime).AddDays(20), 20) });
        registry.Set("/v1/recertifications/due", new[] { new RecertificationDueDto(agent.Id, agent.ExternalKey, agent.Name, Sponsor.Id, LifecycleState.Active, Now.AddDays(-3), null, null, [], []) });

        var html = await ui.As("reader", Reader, RegistryReader).GetStringAsync("/registry/attention");

        Assert.Contains("Contract approval", html, StringComparison.Ordinal);
        Assert.Contains("EXC-OPEN", html, StringComparison.Ordinal);
        Assert.Contains("EXC-SOON", html, StringComparison.Ordinal);
        Assert.Contains("in 20 days", html, StringComparison.Ordinal);
        Assert.Contains("3 days overdue", html, StringComparison.Ordinal);
        Assert.DoesNotContain("EXC-LATER", html, StringComparison.Ordinal);
        Assert.DoesNotContain("EXC-NO", html, StringComparison.Ordinal);
    }

    /// <summary>The catalog pages show tools with whether they change data, and models with what the vendor keeps.</summary>
    [Fact]
    public async Task Catalog_ShowsToolsAndModels()
    {
        var registry = Registry(out var ui);
        using var _ = ui;
        var vendor = new VendorResponse(Guid.NewGuid(), "Model Vendor", [], Now);
        registry.Set("/v1/vendors", new[] { vendor });
        registry.Set("/v1/models", new[] { new ModelResponse("chat-large", vendor.Id, "chat-large-1", [], ["claims"], 30, true, null, "approved", Now) });
        var tool = new ToolResponse("claims_lookup", "Looks up a claim.", "{}", null, ["claims"], ["phi"], null, ToolAttestationStatus.Attested, "hash", Writes: true);
        registry.Set("/v1/catalog/servers", new[]
        {
            new McpServerResponse(Guid.NewGuid(), "claims-mcp", "Claims MCP", "https://claims.test/mcp", "1.0.0", Sponsor.Id, "api://claims", CredentialForwarding.TokenExchange, null,
                ServerStatus.Active, true, [tool], null, null, null, Now, Now),
        });
        var browser = ui.As("reader", Reader, RegistryReader);

        var tools = await browser.GetStringAsync("/registry/tools");
        Assert.Contains("claims_lookup", tools, StringComparison.Ordinal);
        Assert.Contains("<td>Yes</td>", tools, StringComparison.Ordinal);
        var models = await browser.GetStringAsync("/registry/models");
        Assert.Contains("Model Vendor", models, StringComparison.Ordinal);
        Assert.Contains("30 days", models, StringComparison.Ordinal);
    }

    /// <summary>Without a registry token nothing is asked of the registry; without a control-plane role there is no page.</summary>
    [Fact]
    public async Task Access_NeedsBothRoles()
    {
        var registry = Registry(out var ui, Agent("claims-agent", LifecycleState.Active, 3));
        using var _ = ui;

        var html = await ui.As("reader", Reader).GetStringAsync("/registry");
        Assert.Contains("You need a registry role", html, StringComparison.Ordinal);
        Assert.DoesNotContain("claims-agent", html, StringComparison.Ordinal);
        Assert.Empty(registry.Requests);

        Assert.Equal(HttpStatusCode.Forbidden, (await ui.As("registry-only", RegistryReader).GetAsync("/registry")).StatusCode);
    }

    /// <summary>Refusals and outages are messages on the page, not errors or sign-in loops.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "did not accept your sign-in")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "The registry answered 503.")]
    public async Task Failures_AreShown(HttpStatusCode status, string message)
    {
        var registry = Registry(out var ui);
        using var _ = ui;
        registry.Fail("/v1/agents", status);

        using var response = await ui.As("reader", Reader, RegistryReader).GetAsync("/registry");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(message, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>Without a registry configured, the pages and their link do not exist, and no refresh token is asked for.</summary>
    [Fact]
    public async Task WithoutARegistry_ThePagesAreOff()
    {
        using var off = new UiHost(fixture.Api);
        Assert.Equal(HttpStatusCode.NotFound, (await off.As("reader", Reader, RegistryReader).GetAsync("/registry")).StatusCode);
        Assert.DoesNotContain("href=\"/registry\"", await off.As("reader", Reader).GetStringAsync("/"), StringComparison.Ordinal);

        using var offSignIn = new UiHost(fixture.Api, testSignIn: false);
        Assert.DoesNotContain("offline_access", (await offSignIn.As(null).GetAsync("/")).Headers.Location!.Query, StringComparison.Ordinal);
        using var onSignIn = new UiHost(fixture.Api, testSignIn: false, new FakeRegistry());
        Assert.Contains("offline_access", (await onSignIn.As(null).GetAsync("/")).Headers.Location!.Query, StringComparison.Ordinal);
    }

    /// <summary>The control-plane API's own registry reads use paths the registry publishes.</summary>
    [Fact]
    public async Task AgentDirectory_ReadsPublishedPaths()
    {
        var agent = Agent("claims-agent", LifecycleState.Active, 3);
        var registry = Registry(out var ui, agent);
        using var _ = ui;
        using var client = new HttpClient(registry) { BaseAddress = new Uri("https://registry.test/") };
        var directory = new Observability.Core.Directory.RegistryAgentDirectory(client, new NoToken(), TimeProvider.System);

        Assert.Equal("Claims", (await directory.FindAsync(agent.Id, CancellationToken.None))!.BusinessTheme);
        Assert.Contains(Sponsor.Id, await directory.PersonsAsync("sub-dana", CancellationToken.None));
    }

    /// <summary>The refresh token is redeemed once for the registry's scope and never kept; the session ends with the shorter token.</summary>
    [Fact]
    public async Task RegistryToken_IsExchangedAndTheRefreshTokenDropped()
    {
        var provider = new TokenEndpoint(HttpStatusCode.OK, """{"access_token":"for-registry","expires_in":"300","refresh_token":"another"}""");
        var properties = await ExchangeAsync(provider, Now.AddHours(1));

        Assert.Equal("for-registry", properties.GetTokenValue(RegistryToken.Name));
        Assert.Equal("for-api", properties.GetTokenValue("access_token"));
        Assert.Null(properties.GetTokenValue("refresh_token"));
        Assert.InRange(DateTimeOffset.Parse(properties.GetTokenValue("expires_at")!, System.Globalization.CultureInfo.InvariantCulture), Now.AddSeconds(290), Now.AddSeconds(330));
        Assert.Contains("grant_type=refresh_token", provider.Body, StringComparison.Ordinal);
        Assert.Contains(Uri.EscapeDataString(UiHost.RegistryScope), provider.Body, StringComparison.Ordinal);
    }

    /// <summary>A refusal leaves the user signed in without a registry token, and still drops the refresh token.</summary>
    [Fact]
    public async Task RegistryToken_Refused_LeavesTheSessionWithoutIt()
    {
        var properties = await ExchangeAsync(new TokenEndpoint(HttpStatusCode.BadRequest, "{}"), Now.AddHours(1));

        Assert.Null(properties.GetTokenValue(RegistryToken.Name));
        Assert.Null(properties.GetTokenValue("refresh_token"));
        Assert.Equal("for-api", properties.GetTokenValue("access_token"));
    }

    /// <summary>The registry address must be HTTPS outside a developer's own machine, and needs its scope.</summary>
    [Theory]
    [InlineData("http://registry.test", "s", true, false)]
    [InlineData("http://localhost:5080", "s", false, false)]
    [InlineData("http://localhost:5080", "s", true, true)]
    [InlineData("https://registry.test", "", true, false)]
    [InlineData("", "", true, true)]
    public void Options_RefuseAnInsecureRegistry(string url, string scope, bool development, bool valid)
    {
        var file = Path.GetTempFileName();
        var options = new UiOptions
        {
            ApiUrl = "https://api.test", Authority = "https://idp.test", ClientId = "ui", ClientSecretFile = file, ApiScope = "api", DataProtectionRedis = "redis",
            DataProtectionCertificateFile = file, RegistryUrl = url, RegistryScope = scope,
        };

        var refused = Record.Exception(() => options.Validate(development));

        File.Delete(file);
        Assert.Equal(valid, refused is null);
        if (refused is not null) Assert.Contains("Registry", refused.Message, StringComparison.Ordinal);
    }

    private static async Task<AuthenticationProperties> ExchangeAsync(TokenEndpoint provider, DateTimeOffset expiresAt)
    {
        var properties = new AuthenticationProperties();
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = "for-api" },
            new AuthenticationToken { Name = "refresh_token", Value = "refresh" },
            new AuthenticationToken { Name = "expires_at", Value = expiresAt.ToString("o") },
        ]);
        using var client = new HttpClient(provider);
        await RegistryToken.ExchangeAsync(
            properties, new Uri("https://idp.test/token"), "secret", client, new UiOptions { ClientId = UiHost.ClientId, RegistryScope = UiHost.RegistryScope }, TimeProvider.System,
            NullLogger.Instance, CancellationToken.None);
        return properties;
    }

    private FakeRegistry Registry(out UiHost ui, params AgentResponse[] agents)
    {
        var registry = new FakeRegistry();
        registry.Set("/v1/agents", agents);
        foreach (var agent in agents) registry.Set($"/v1/agents/{agent.Id}", agent);
        registry.Set("/v1/persons", new[] { Sponsor });
        registry.Set("/v1/themes", new[] { Theme });
        registry.Set("/v1/reports/completeness", new CompletenessReport(agents.Length, agents.Length, []));
        ui = new UiHost(fixture.Api, registry: registry);
        return registry;
    }

    private static AgentResponse Agent(string key, LifecycleState state, int tier) => new(
        Guid.NewGuid(), key, key, Sponsor.Id, null, null, AgentClass.Application, tier, ["phi"], true, Theme.Id, CreatedVia.EngineeringPipeline, null, state, [], [], [], Now, Now);

    private static AccessContractResponse Contract(Guid agent, int version, ContractStatus status, string tool) => new(
        Guid.NewGuid(), agent, version, status, Now, null, 60, [new ContractGrantDto("pharmacy_user", "claims-mcp", tool, ["claims"], 30)], "pipeline", null, null,
        status == ContractStatus.Approved, [], Now, Now);

    private static ControlExceptionResponse Exception(string reference, string status, int days) => new(
        Guid.NewGuid(), reference, "mcp-gateway", "admin-mfa", null, null, "Migration", DateOnly.FromDateTime(Now.UtcDateTime).AddDays(days), status, "editor", Now, null, null, null);

    /// <summary>A token source without a token.</summary>
    private sealed class NoToken : Platform.Policy.Client.Auth.IRegistryTokenSource
    {
        public Task<string?> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }

    /// <summary>A token endpoint with one answer.</summary>
    private sealed class TokenEndpoint(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(answer, null, "application/json") };
        }
    }

    /// <summary>The control-plane API the pages' host needs.</summary>
    public sealed class Fixture : IDisposable
    {
        private readonly ReplayTests.Fixture _replay = new();

        public ObservabilityHost Api => _replay.Host;

        public void Dispose() => _replay.Dispose();
    }
}
