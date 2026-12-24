using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Gateway.Admin;
using Gateway.Identity;
using Gateway.Routing.Backend;
using Gateway.TestSupport;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Controls.Model;
using Platform.Identity;
using Platform.Policy.Client;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real gateway with stub issuers (agents, humans, a SAML IdP), a fake registry, and the SDK-built test backend.
/// Everything security-relevant (token validation, sessions, policy, forwarding) runs unmodified, backend-mtls included: the
/// backend client loads a self-signed client certificate, though its requests are then served in process.
/// </summary>
/// <param name="backend">Test backend.</param>
/// <param name="overrides">Extra configuration.</param>
public sealed class TestGatewayFactory(TestBackend backend, IReadOnlyDictionary<string, string?>? overrides = null) : WebApplicationFactory<Program>
{
    /// <summary>Audience every test token targets.</summary>
    public const string Audience = TestDefaults.Audience;

    /// <summary>The gateway's backend client certificate (PFX without a password), written once per test run.</summary>
    public static string ClientCertificatePath => ClientCertificate.Value;

    private static readonly Lazy<string> ClientCertificate = new(WriteClientCertificate);

    /// <summary>Issuer trusted for agent (actor) tokens only.</summary>
    public TestIssuer AgentIssuer { get; } = new(TestDefaults.AgentIssuer, TestDefaults.AgentClaims);

    /// <summary>Issuer trusted for human (subject) tokens only.</summary>
    public TestIssuer HumanIssuer { get; } = new(TestDefaults.HumanIssuer);

    /// <summary>SAML 2.0 IdP trusted for human (subject) assertions.</summary>
    public TestSamlIssuer SamlIssuer { get; } = new("https://saml-humans.test/idp", "https://saml-humans.test/metadata.xml");

    /// <summary>Token endpoint of the human IdP (served by <see cref="IdpMetadata"/> when a test scripts it).</summary>
    public const string ExchangeEndpoint = TestDefaults.HumanIssuer + "/protocol/openid-connect/token";

    /// <summary>Issuer for gateway administrators.</summary>
    public TestIssuer AdminIssuer { get; } = new("https://admins.test");

    /// <summary>Admin plane port.</summary>
    public const int AdminPort = 8081;

    /// <summary>Data-plane (MCP) port.</summary>
    public const int DataPlanePort = 8080;

    /// <summary>Audience of admin tokens.</summary>
    public const string AdminAudience = "gateway-admin";

    /// <summary>Stub serving all issuers' metadata.</summary>
    public StubHttpHandler IdpMetadata { get; } = new();

    /// <summary>Routes backend requests by host; the primary test backend serves the default catalog endpoint.</summary>
    public HostRoutingHandler Backends { get; } = CreateBackends(backend);

    /// <summary>The fake registry.</summary>
    public FakePolicyProvider Policies { get; } = new();

    /// <summary>
    /// Configures the gateway for tests.
    /// </summary>
    /// <param name="builder">Web host builder.</param>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        AgentIssuer.Publish(IdpMetadata);
        HumanIssuer.Publish(IdpMetadata);
        AdminIssuer.Publish(IdpMetadata);
        SamlIssuer.Publish(IdpMetadata);

        builder.UseEnvironment("Testing");
        builder.ConfigureLogging(logging => logging.AddProvider(new ErrorLogProvider()));
        builder.ConfigureAppConfiguration(config =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Gateway:Environment"] = "prod",
                ["Gateway:PublicBaseUrl"] = "https://gateway.test",
                ["State:Store"] = "InMemory",
                ["State:AllowInMemory"] = "true",
                ["Backend:ClientCertificatePath"] = ClientCertificatePath,
                ["Integrations:Policy"] = "registry",
                ["Registry:BaseUrl"] = "https://registry.test",
                ["Registry:AuthMode"] = "None",
                ["Messaging:Provider"] = "InMemory",
                ["Audit:Transport"] = "InMemory",
                ["Audit:FlushInterval"] = "00:00:00.010",
                ["Siem:Transport"] = "InMemory",
                ["Inspection:SampleRate"] = "1",
                ["Messaging:SubscriptionName"] = "mcp-gateway-tests",
                ["PolicyCache:LocalTtl"] = "00:00:00",
                ["PolicyCache:RevalidateAfter"] = "00:00:00",
                ["Admin:Port"] = AdminPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Admin:Authority"] = AdminIssuer.Issuer,
                ["Admin:Audience"] = AdminAudience,
                ["IdentityProviders:0:Id"] = "agents",
                ["IdentityProviders:0:Type"] = "oidc",
                ["IdentityProviders:0:Issuer"] = AgentIssuer.Issuer,
                ["IdentityProviders:0:Audiences:0"] = Audience,
                ["IdentityProviders:0:Roles:0"] = "Actor",
                ["IdentityProviders:0:RequiredScopes:0"] = TestDefaults.AgentScope,
                ["IdentityProviders:1:Id"] = "humans",
                ["IdentityProviders:1:Type"] = "oidc",
                ["IdentityProviders:1:Issuer"] = HumanIssuer.Issuer,
                ["IdentityProviders:1:Audiences:0"] = Audience,
                ["IdentityProviders:1:Roles:0"] = "Subject",
                ["IdentityProviders:1:AllowUnscopedTokens"] = "true",
                ["IdentityProviders:2:Id"] = "saml-humans",
                ["IdentityProviders:2:Type"] = "saml2",
                ["IdentityProviders:2:Issuer"] = SamlIssuer.EntityId,
                ["IdentityProviders:2:MetadataUrl"] = SamlIssuer.MetadataUrl,
                ["IdentityProviders:2:Audiences:0"] = Audience,
                ["IdentityProviders:2:Roles:0"] = "Subject",
                ["IdentityProviders:2:AllowUnscopedTokens"] = "true",
            };
            foreach (var (key, value) in overrides ?? new Dictionary<string, string?>()) settings[key] = value;
            config.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(PlatformIdentityServiceCollectionExtensions.MetadataClientName).ConfigurePrimaryHttpMessageHandler(() => IdpMetadata);
            services.AddHttpClient(GatewayIdentityServiceCollectionExtensions.ExchangeClientName).ConfigurePrimaryHttpMessageHandler(() => IdpMetadata);
            services.Configure<JwtBearerOptions>(GatewayAdminServiceCollectionExtensions.Scheme, o => o.BackchannelHttpHandler = IdpMetadata);
            services.AddHttpClient(McpBackendClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => Backends);
            services.RemoveAll<IControlExceptionVerifier>();
            services.AddSingleton<IControlExceptionVerifier, TestExceptionApprovals>();
            if (overrides?.GetValueOrDefault("Integrations:Policy") != "file")
            {
                services.RemoveAll<IPolicySource>();
                services.AddSingleton<IPolicySource>(Policies);
            }
        });
    }

    /// <summary>
    /// Writes a self-signed client certificate to a temporary PFX file.
    /// </summary>
    private static string WriteClientCertificate()
    {
        using var key = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=mcp-gateway.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var path = Path.Combine(Path.GetTempPath(), $"gateway-tests-client-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
        return path;
    }

    /// <summary>
    /// Routes the default catalog endpoint's host to the primary backend.
    /// </summary>
    private static HostRoutingHandler CreateBackends(TestBackend primary)
    {
        var backends = new HostRoutingHandler();
        backends.Map(new Uri(TestPolicies.Endpoint).Host, primary);
        return backends;
    }

    /// <summary>
    /// Creates an HTTP client for the admin port, authenticated as an administrator.
    /// </summary>
    /// <param name="roles">Roles in the admin token.</param>
    /// <param name="mfa">Whether the token proves MFA.</param>
    /// <returns>The client.</returns>
    public HttpClient Admin(string[]? roles = null, bool mfa = true)
    {
        var client = Listener(AdminPort);
        var claims = new Dictionary<string, object> { ["roles"] = roles ?? ["Gateway.Admin"] };
        if (mfa) claims["amr"] = new[] { "pwd", "mfa" };
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AdminIssuer.Token("admin-1", AdminAudience, claims));
        return client;
    }

    /// <summary>
    /// Creates an HTTP client whose requests arrive on a listener port. The test server has no sockets, so the port is
    /// set on the connection as Kestrel reports it; the Host header (from <paramref name="authority"/>) is the client's
    /// own claim.
    /// </summary>
    /// <param name="localPort">Listener port the requests arrive on.</param>
    /// <param name="authority">Host and port the requests name, defaulting to the listener's.</param>
    /// <returns>The client.</returns>
    public HttpClient Listener(int localPort, string? authority = null) =>
        new(Server.CreateHandler(http => http.Connection.LocalPort = localPort)) { BaseAddress = new Uri($"http://{authority ?? $"localhost:{localPort}"}") };

    /// <summary>
    /// Creates a raw MCP client for an agent principal acting for a human with the given persona.
    /// </summary>
    /// <param name="agentPrincipal">Agent principal (actor <c>sub</c>).</param>
    /// <param name="persona">Human persona (subject <c>persona</c> claim).</param>
    /// <returns>The client.</returns>
    public McpTestClient Agent(string agentPrincipal, string persona = TestPolicies.Persona) =>
        new(CreateClient(), AgentIssuer.Token(agentPrincipal), SubjectToken(persona));

    /// <summary>
    /// Creates a stateless (MCP 2026-07-28) raw client for an agent principal acting for a human with the given persona.
    /// </summary>
    /// <param name="agentPrincipal">Agent principal (actor <c>sub</c>).</param>
    /// <param name="persona">Human persona (subject <c>persona</c> claim).</param>
    /// <param name="capabilities">Client capabilities declared on every request.</param>
    /// <param name="subject">Human principal.</param>
    /// <returns>The client.</returns>
    public StatelessMcpClient ModernAgent(string agentPrincipal, string persona = TestPolicies.Persona, System.Text.Json.Nodes.JsonObject? capabilities = null, string subject = "human-1") =>
        new(CreateClient(), AgentIssuer.Token(agentPrincipal), SubjectToken(persona, subject), capabilities);

    /// <summary>
    /// A subject token for a human with the given persona.
    /// </summary>
    /// <param name="persona">Persona claim.</param>
    /// <param name="subject">Human principal.</param>
    /// <returns>The token.</returns>
    public string SubjectToken(string persona = TestPolicies.Persona, string subject = "human-1") =>
        HumanIssuer.Token(subject, claims: new Dictionary<string, object> { ["persona"] = persona });
}
