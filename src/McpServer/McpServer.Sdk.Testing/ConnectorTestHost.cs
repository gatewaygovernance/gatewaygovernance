using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Manifest;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using Platform.Audit;
using Platform.Audit.Transports;
using Platform.Identity;
using Platform.Policy;
using Platform.Policy.Client;
using Platform.Testing;

namespace McpServer.Sdk.Testing;

/// <summary>
/// Runs a connector in-process exactly as deployed, with its dependencies replaced by test doubles: a person issuer, an
/// in-memory registry, the gateway's client certificate on every request, in-memory audit and state. Connect an MCP
/// client as the gateway would with <see cref="ConnectAsync(string, string?)"/>.
/// </summary>
/// <typeparam name="TEntry">A type in the connector's entry assembly (usually <c>Program</c>).</typeparam>
public class ConnectorTestHost<TEntry> : WebApplicationFactory<TEntry>
    where TEntry : class
{
    /// <summary>The agent principal the gateway vouches for.</summary>
    public const string AgentPrincipal = "spn-test-agent";

    /// <summary>The connector's audience under test (replaces the configured one, so tokens are always bound to it).</summary>
    public const string Audience = "api://connector-under-test";

    /// <summary>
    /// Creates the host.
    /// </summary>
    public ConnectorTestHost()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=mcp-gateway.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        GatewayCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }

    /// <summary>Issuer of people's (exchanged) tokens.</summary>
    public TestIssuer People { get; } = new("https://people.issuer.test");

    /// <summary>Issuer of agent tokens, trusted only when a test configures passthrough (<see cref="ConnectPassthroughAsync"/>).</summary>
    public TestIssuer Agents { get; } = new("https://agents.issuer.test");

    /// <summary>The registry.</summary>
    public TestRegistry Registry { get; } = new();

    /// <summary>The gateway's client certificate.</summary>
    public X509Certificate2 GatewayCertificate { get; }

    /// <summary>Extra settings applied over the test defaults; set them before the host first starts.</summary>
    public Dictionary<string, string?> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether requests carry the gateway's certificate (turn off to test a direct, non-gateway call).</summary>
    public bool ThroughGateway { get; set; } = true;

    /// <summary>The connector's options.</summary>
    public ConnectorOptions Options => Services.GetRequiredService<IOptions<ConnectorOptions>>().Value;

    /// <summary>The connector's governed tools.</summary>
    public ToolCatalog Catalog => Services.GetRequiredService<ToolCatalog>();

    /// <summary>The connector's governed prompts and resources.</summary>
    public ContextCatalog Context => Services.GetRequiredService<ContextCatalog>();

    /// <summary>Audit events delivered so far.</summary>
    public IReadOnlyList<AuditEvent> Audit => [.. Services.GetRequiredKeyedService<InMemoryEventTransport>("Audit").Delivered];

    /// <summary>
    /// Compares a committed registration with the one the code generates from the connector's own
    /// <c>appsettings.json</c> (the test overrides do not leak into it).
    /// </summary>
    /// <param name="committedPath">Path of the committed manifest.</param>
    /// <returns><c>null</c> when they match, else what to do.</returns>
    public string? ManifestDrift(string committedPath)
    {
        var registered = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json").Build()
            .GetSection(ConnectorOptions.SectionName).Get<ConnectorOptions>() ?? throw new InvalidOperationException("appsettings.json has no McpServer section.");
        var generated = ServerManifest.Render(registered, Catalog, Context).ReplaceLineEndings("\n").TrimEnd();
        var committed = File.Exists(committedPath) ? File.ReadAllText(committedPath).ReplaceLineEndings("\n").TrimEnd() : null;
        return committed == generated ? null : $"{committedPath} differs from the code; run the connector with --write-manifest and submit the result for re-registration (MS-08).";
    }

    /// <summary>
    /// Grants every tool, prompt and resource to the given personas in a fresh access contract for
    /// <see cref="AgentPrincipal"/>.
    /// </summary>
    /// <param name="personas">Personas and their audiences (<c>internal</c> or <c>external</c>).</param>
    /// <returns>The registered policy.</returns>
    public EffectivePolicyDto Contract(IReadOnlyDictionary<string, string> personas)
    {
        var policy = TestRegistry.Contract(AgentPrincipal, Options, Catalog, personas, context: Context);
        Registry.Register(policy);
        return policy;
    }

    /// <summary>
    /// Mints the token the gateway's exchange would deliver for a person: this server's audience, the persona, and the
    /// given scopes (every tool, prompt and resource scope by default, never the re-identification scope).
    /// </summary>
    /// <param name="persona">Persona.</param>
    /// <param name="scopes">Scopes, or <c>null</c> for every capability scope.</param>
    /// <param name="audience">Audience override (to test audience binding).</param>
    /// <returns>The token.</returns>
    public string PersonToken(string persona, IEnumerable<string>? scopes = null, string? audience = null) =>
        People.Token($"person-{persona}", audience ?? Options.Audience, new Dictionary<string, object>
        {
            ["persona"] = persona,
            ["scope"] = string.Join(' ', scopes ?? CapabilityScopes),
        });

    /// <summary>Every scope a tool, prompt or resource of the connector requires.</summary>
    public IReadOnlyList<string> CapabilityScopes =>
        [.. Catalog.Tools.Select(t => t.RequiredScope).Concat(Context.Prompts.Select(p => p.RequiredScope)).Concat(Context.Resources.Select(r => r.RequiredScope)).Distinct()];

    /// <summary>
    /// Connects an MCP client as the gateway would under token exchange.
    /// </summary>
    /// <param name="persona">Persona of the person.</param>
    /// <param name="token">Token override (defaults to <see cref="PersonToken"/>).</param>
    /// <returns>The client.</returns>
    public Task<McpClient> ConnectAsync(string persona, string? token = null) =>
        ConnectAsync(new Dictionary<string, string> { ["Authorization"] = $"Bearer {token ?? PersonToken(persona)}", [Options.ActorHeader] = AgentPrincipal });

    /// <summary>
    /// Connects an MCP client with the given credential headers.
    /// </summary>
    /// <param name="headers">Headers sent on every request.</param>
    /// <returns>The client.</returns>
    public Task<McpClient> ConnectAsync(IDictionary<string, string> headers)
    {
        var http = CreateClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, Options.Path),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = headers,
            },
            http,
            ownsHttpClient: true);
        return McpClient.CreateAsync(transport);
    }

    /// <summary>
    /// Connects an MCP client as the gateway would under <c>passthrough-mtls</c>: the agent token in
    /// <c>Authorization</c> and the person's token in the subject header. The host must be configured for passthrough
    /// with the agent issuer trusted (<see cref="PassthroughSettings"/>).
    /// </summary>
    /// <param name="agentToken">Agent token.</param>
    /// <param name="personToken">Person token.</param>
    /// <returns>The client.</returns>
    public Task<McpClient> ConnectPassthroughAsync(string agentToken, string personToken) =>
        ConnectAsync(new Dictionary<string, string> { ["Authorization"] = $"Bearer {agentToken}", [Options.SubjectTokenHeader] = personToken });

    /// <summary>
    /// Settings that switch the host to <c>passthrough-mtls</c>, trusting <see cref="Agents"/> for agents. Both tokens
    /// then carry the gateway's audience.
    /// </summary>
    /// <param name="gatewayAudience">The gateway's audience.</param>
    /// <returns>The settings.</returns>
    public Dictionary<string, string?> PassthroughSettings(string gatewayAudience) => new()
    {
        ["McpServer:Forwarding"] = CredentialForwardingNames.PassthroughMtls,
        ["IdentityProviders:0:Audiences:0"] = gatewayAudience,
        ["IdentityProviders:1:Id"] = "agents",
        ["IdentityProviders:1:Type"] = "oidc",
        ["IdentityProviders:1:Issuer"] = Agents.Issuer,
        ["IdentityProviders:1:Roles:0"] = nameof(TokenRole.Actor),
        ["IdentityProviders:1:Audiences:0"] = gatewayAudience,
    };

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["McpServer:Audience"] = Audience,
            ["McpServer:Gateway:AllowWithoutCertificate"] = "false",
            ["McpServer:Gateway:CertificateSource"] = "Connection",
            ["McpServer:Gateway:Thumbprints:0"] = Convert.ToHexString(SHA256.HashData(GatewayCertificate.RawData)),
            ["IdentityProviders:0:Id"] = "people",
            ["IdentityProviders:0:Type"] = "oidc",
            ["IdentityProviders:0:Issuer"] = People.Issuer,
            ["IdentityProviders:0:Roles:0"] = nameof(TokenRole.Subject),
            ["IdentityProviders:0:Audiences:0"] = Audience,
            ["Registry:BaseUrl"] = "https://registry.test",
            ["Registry:AuthMode"] = "None",
            ["State:Store"] = "InMemory",
            ["State:AllowInMemory"] = "true",
            ["Audit:Transport"] = "InMemory",
            ["Audit:FlushInterval"] = "00:00:00.010",
            ["PolicyCache:LocalTtl"] = "00:00:00",
            ["PolicyCache:RevalidateAfter"] = "00:00:00",
            ["Telemetry:SubjectHmacKey"] = "connector-test-subject-key-0123456789abcdef",
        }).AddInMemoryCollection(Settings));
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(PlatformIdentityServiceCollectionExtensions.MetadataClientName).ConfigurePrimaryHttpMessageHandler(() => new TestIssuers(People, Agents));
            services.RemoveAll<IPolicySource>();
            services.AddSingleton<IPolicySource>(Registry);
            services.AddSingleton<IStartupFilter>(new GatewayCertificateFilter(this));
        });
    }

    /// <summary>
    /// Presents the gateway's certificate on every request, as the mutual-TLS listener would see it.
    /// </summary>
    /// <param name="host">The host.</param>
    private sealed class GatewayCertificateFilter(ConnectorTestHost<TEntry> host) : IStartupFilter
    {
        /// <inheritdoc />
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, nextMiddleware) =>
            {
                if (host.ThroughGateway) http.Connection.ClientCertificate = host.GatewayCertificate;
                await nextMiddleware(http);
            });
            next(app);
        };
    }
}
