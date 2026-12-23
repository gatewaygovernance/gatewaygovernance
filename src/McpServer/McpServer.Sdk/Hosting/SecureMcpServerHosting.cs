using McpServer.Sdk.Audit;
using McpServer.Sdk.Authorization;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Identity;
using McpServer.Sdk.Pipeline;
using McpServer.Sdk.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using Platform.Audit;
using Platform.Configuration;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Observability;
using Platform.Policy;
using Platform.Policy.Client;
using Platform.Policy.Client.Caching;
using Platform.State;
using Platform.State.Enforcement;
using Platform.State.RateLimiting;

namespace McpServer.Sdk.Hosting;

/// <summary>
/// Builds a connector on the SDK (ADR-0020): <c>builder.AddSecureMcpServer().WithGovernedTools&lt;T&gt;()</c> (and
/// <c>WithGovernedPrompts</c> or <c>WithGovernedResources</c> for read-only context), then <c>app.MapSecureMcpServer()</c>. Every security primitive is wired here and none can be turned off by a connector:
/// gateway channel, token validation and audience binding, dual-token authorization, next-call deny, rate limits,
/// projection, de-identification, fail-closed audit, forced log redaction, stateless streamable HTTP, telemetry and health endpoints.
/// </summary>
public static class SecureMcpServerHosting
{
    /// <summary>Health-check tag gating readiness.</summary>
    public const string ReadinessTag = "ready";

    /// <summary>
    /// Registers the SDK.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The MCP server builder, for <c>WithGovernedTools</c>.</returns>
    /// <exception cref="InvalidOperationException">When log redaction is turned off.</exception>
    public static IMcpServerBuilder AddSecureMcpServer(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        configuration.AddPlatformSources();
        ObservabilityExtensions.RequireRedaction(configuration, "a connector (MS-12)");

        var section = configuration.GetSection(ConnectorOptions.SectionName);
        var services = builder.Services;
        services.Configure<ConnectorOptions>(section);
        ConfigureKestrel(builder, section);

        services.AddHttpContextAccessor();
        services.TryAddSingleton(TimeProvider.System);
        AddIdentity(services, configuration);
        AddPolicy(services, configuration);
        services.AddEventSink(configuration, InvocationAudit.SinkName);
        services.AddSingleton<InvocationAudit>();
        services.Configure<TelemetryOptions>(configuration.GetSection(TelemetryOptions.SectionName));
        services.AddSingleton<SubjectPseudonymizer>();
        services.AddPlatformObservability(
            configuration,
            section[nameof(ConnectorOptions.Key)] is { Length: > 0 } key ? key : "mcp-server",
            tracing => tracing.AddSource(McpServerTelemetry.SourceName),
            metrics => metrics.AddMeter(McpServerTelemetry.SourceName, "Platform.Audit"));

        services.AddSingleton<ToolCatalog>();
        services.AddSingleton<ContextCatalog>();
        services.AddHealthChecks()
            .AddCheck<IdentityProviderHealthCheck>("identity-providers", tags: [ReadinessTag])
            .AddCheck<AuditHealthCheck>("audit", tags: [ReadinessTag]);

        return services.AddMcpServer(mcp => mcp.ServerInfo = new Implementation
            {
                Name = section[nameof(ConnectorOptions.Key)] ?? "mcp-server",
                Version = section[nameof(ConnectorOptions.Version)] ?? "1.0.0",
            })
            .WithHttpTransport(http => http.Stateless = true)
            .WithRequestFilters(filters =>
            {
                filters.AddCallToolFilter(ToolFilters.Call);
                filters.AddListToolsFilter(ToolFilters.List);
                filters.AddGetPromptFilter(ContextFilters.Get);
                filters.AddListPromptsFilter(ContextFilters.ListPrompts);
                filters.AddReadResourceFilter(ContextFilters.Read);
                filters.AddListResourcesFilter(ContextFilters.ListResources);
                filters.AddListResourceTemplatesFilter(ContextFilters.ListTemplates);
            });
    }

    /// <summary>
    /// Registers a tool type. Each <c>[McpServerTool]</c> method must carry <see cref="ToolGovernanceAttribute"/>, an
    /// explicit name and structured output; startup fails otherwise.
    /// </summary>
    /// <typeparam name="TTools">Tool type.</typeparam>
    /// <param name="builder">MCP server builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static IMcpServerBuilder WithGovernedTools<TTools>(this IMcpServerBuilder builder)
        where TTools : class
    {
        builder.Services.AddSingleton<GovernedToolType>(new GovernedToolType(typeof(TTools)));
        return builder.WithTools<TTools>();
    }

    /// <summary>
    /// Registers a prompt type (MS-F05). Each <c>[McpServerPrompt]</c> method must carry
    /// <see cref="ContextGovernanceAttribute"/>, an explicit name and a description; startup fails otherwise.
    /// </summary>
    /// <typeparam name="TPrompts">Prompt type.</typeparam>
    /// <param name="builder">MCP server builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static IMcpServerBuilder WithGovernedPrompts<TPrompts>(this IMcpServerBuilder builder)
        where TPrompts : class
    {
        builder.Services.AddSingleton<GovernedContextType>(new GovernedContextType(typeof(TPrompts)));
        return builder.WithPrompts<TPrompts>();
    }

    /// <summary>
    /// Registers a resource type (MS-F05). Each <c>[McpServerResource]</c> method must carry
    /// <see cref="ContextGovernanceAttribute"/>, an explicit name, a description, and a static URI or a template of
    /// simple variables; startup fails otherwise.
    /// </summary>
    /// <typeparam name="TResources">Resource type.</typeparam>
    /// <param name="builder">MCP server builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static IMcpServerBuilder WithGovernedResources<TResources>(this IMcpServerBuilder builder)
        where TResources : class
    {
        builder.Services.AddSingleton<GovernedContextType>(new GovernedContextType(typeof(TResources)));
        return builder.WithResources<TResources>();
    }

    /// <summary>
    /// Validates the connector and maps its endpoints: MCP behind the guard, protected-resource metadata, and health.
    /// </summary>
    /// <param name="app">Built application.</param>
    /// <returns>The application for chaining.</returns>
    /// <exception cref="InvalidOperationException">On invalid options, identity configuration or tools, or with log redaction off.</exception>
    public static WebApplication MapSecureMcpServer(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<ConnectorOptions>>().Value;
        options.Validate(app.Environment.IsDevelopment());
        ObservabilityExtensions.RequireRedaction(app.Configuration, "a connector (MS-12)");
        RequireAudienceBinding(app.Configuration, options);
        var tools = app.Services.GetRequiredService<ToolCatalog>();
        var context = app.Services.GetRequiredService<ContextCatalog>();
        if (tools.Tools.Count == 0 && context.Prompts.Count == 0 && context.Resources.Count == 0)
            throw new InvalidOperationException("The connector declares no tools, prompts or resources.");
        _ = app.Services.GetRequiredService<IdentityProviderRegistry>();

        app.Use(async (http, next) =>
        {
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "no-store";
            await next(http);
        });
        app.UseRouting();
        app.UseMiddleware<McpCallGuard>();
        app.MapMcp(options.Path).WithMetadata(GuardedMcpEndpoint.Instance);
        app.MapProtectedResourceMetadata(options.Path);
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadinessTag) });
        return app;
    }

    /// <summary>
    /// Token validation against the trusted issuer set (HI-04), built-in provider types only: a connector cannot load
    /// identity plugins.
    /// </summary>
    private static void AddIdentity(IServiceCollection services, IConfiguration configuration)
    {
        services.AddTrustedIssuers(() => ToolScopesReplaceProviderScopes(configuration));
        services.AddSingleton<GatewayChannel>();
        services.AddSingleton<CallerAuthenticator>();
    }

    /// <summary>
    /// Access contracts from the registry with the platform's policy cache (invalidated on change, fail closed after the
    /// hard TTL), enforcement actions for next-call deny, and rate limits; Redis-backed when <c>State:Store</c> says so.
    /// </summary>
    private static void AddPolicy(IServiceCollection services, IConfiguration configuration)
    {
        services.AddGatewayState(configuration);
        services.AddRegistryPolicyClient(configuration);
        services.Configure<PolicyCacheOptions>(configuration.GetSection(PolicyCacheOptions.SectionName));
        services.TryAddSingleton<IPolicySource>(provider => provider.GetRequiredService<RegistryPolicyClient>());
        services.AddStateBacked<IPolicyCacheStore, RedisPolicyCacheStore, InMemoryPolicyCacheStore>();
        services.TryAddSingleton(new PolicyCacheMetrics(McpServerTelemetry.PolicyLookups));
        services.TryAddSingleton<IPolicyProvider, CachedPolicyProvider>();
        services.AddStateBacked<IEnforcementStore, RedisEnforcementStore, InMemoryEnforcementStore>();
        services.AddStateBacked<IRateLimiter, RedisRateLimiter, InMemoryRateLimiter>();
        services.AddSingleton<CapabilityAuthorizer>();
    }

    /// <summary>
    /// Mutual TLS toward the gateway when Kestrel terminates TLS: a client certificate is required, and trust is the
    /// thumbprint pin checked per request, so the gateway's private CA need not be in the machine store.
    /// </summary>
    private static void ConfigureKestrel(WebApplicationBuilder builder, IConfigurationSection section)
    {
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            var options = section.Get<ConnectorOptions>() ?? new ConnectorOptions();
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = options.MaxRequestBytes;
            if (options.Gateway is { CertificateSource: GatewayCertificateSource.Connection, AllowWithoutCertificate: false })
            {
                kestrel.ConfigureHttpsDefaults(https =>
                {
                    https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                    https.AllowAnyClientCertificate();
                });
            }
        });
    }

    /// <summary>
    /// Every call needs its tool's scope (MS-10), which is stricter than a provider-wide scope list (token-scopes), so a
    /// provider entry without <c>RequiredScopes</c> is accepted here instead of failing startup.
    /// </summary>
    private static IConfigurationSection ToolScopesReplaceProviderScopes(IConfiguration configuration)
    {
        var overrides = configuration.GetSection(IdentityProviderOptions.SectionName).GetChildren()
            .Where(entry => !entry.GetSection(nameof(IdentityProviderOptions.RequiredScopes)).GetChildren().Any())
            .ToDictionary(entry => $"{entry.Path}:{nameof(IdentityProviderOptions.AllowUnscopedTokens)}", _ => (string?)"true");
        return new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(overrides).Build()
            .GetSection(IdentityProviderOptions.SectionName);
    }

    /// <summary>
    /// Under token exchange, every provider trusted for the person must accept exactly this server's audience (MS-01):
    /// a provider that also accepts the gateway's audience would admit a token meant for another hop.
    /// </summary>
    private static void RequireAudienceBinding(IConfiguration configuration, ConnectorOptions options)
    {
        if (options.Forwarding != CredentialForwardingNames.TokenExchange) return;
        foreach (var entry in configuration.GetSection(IdentityProviderOptions.SectionName).GetChildren())
        {
            var provider = entry.Get<IdentityProviderOptions>();
            if (provider is null || !provider.Roles.Contains(TokenRole.Subject)) continue;
            if (provider.Audiences.Count != 1 || provider.Audiences[0] != options.Audience)
            {
                throw new InvalidOperationException($"Identity provider '{provider.Id}' must accept exactly the audience '{options.Audience}' (MS-01).");
            }
        }
    }
}

/// <summary>
/// One tool type registered with <c>WithGovernedTools</c>.
/// </summary>
/// <param name="Type">The type.</param>
public sealed record GovernedToolType(Type Type);

/// <summary>
/// Ready only while audit accepts events, since a connector refuses calls it cannot audit.
/// </summary>
/// <param name="audit">The audit sink.</param>
public sealed class AuditHealthCheck([FromKeyedServices(InvocationAudit.SinkName)] EventSink audit) : IHealthCheck
{
    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(audit.IsAccepting ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Audit is not accepting events."));
}
