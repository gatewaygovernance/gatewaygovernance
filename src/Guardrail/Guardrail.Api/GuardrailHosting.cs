using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Platform.Configuration;
using Platform.Guardrail;
using Platform.Guardrail.Contract;
using Platform.Guardrail.Detectors;
using Platform.Guardrail.Safety;
using Platform.Observability;
using Platform.Configuration.Hosting;

namespace Guardrail.Api;

/// <summary>
/// Guardrail service settings (<c>Guardrail</c> section).
/// </summary>
public sealed class GuardrailServiceOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Guardrail";

    /// <summary>Packs run when a request names none.</summary>
    public List<string> DefaultPacks { get; set; } = ["payment-card", "financial-account", "health-record", "health-identifiers", "common-pii", "government-id"];

    /// <summary>Action per finding kind; unlisted kinds get <see cref="DefaultAction"/>.</summary>
    public Dictionary<string, string> Actions { get; set; } = [];

    /// <summary>Action for unlisted kinds. Default <c>block</c>, the safe choice when the caller enforces actions.</summary>
    public string DefaultAction { get; set; } = "block";

    /// <summary>Packs defined in configuration.</summary>
    public List<CustomPackSettings> CustomPacks { get; set; } = [];

    /// <summary>Presidio analyzer base URL; unset disables entity recognition.</summary>
    public string? PresidioEndpoint { get; set; }

    /// <summary>Content-safety rules added to the built-in ones; a rule may define a new category.</summary>
    public List<SafetyRuleSettings> SafetyRules { get; set; } = [];

    /// <summary>A model-based content-safety classifier run beside the rules; off unless an endpoint is set.</summary>
    public SafetyClassifierSettings SafetyClassifier { get; set; } = new();

    /// <summary>Largest request body accepted, in bytes.</summary>
    public long MaxRequestBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>
    /// A configured pack.
    /// </summary>
    public sealed class CustomPackSettings
    {
        /// <summary>Pack id.</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>Finding kind to pattern.</summary>
        public Dictionary<string, string> Patterns { get; set; } = [];
    }

    /// <summary>
    /// The model-based classifier (<see cref="HttpSafetyClassifier"/>).
    /// </summary>
    public sealed class SafetyClassifierSettings
    {
        /// <summary>Classify endpoint; unset disables the classifier.</summary>
        public string? Endpoint { get; set; }

        /// <summary>Categories the classifier scores; <c>null</c> means the built-in categories.</summary>
        public List<string>? Categories { get; set; }

        /// <summary>Timeout; a slow classifier fails the inspection, and the caller fails closed.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);
    }
}

/// <summary>
/// Wires the guardrail service: JWT bearer authentication (any OIDC issuer), the <c>Guardrail.Inspect</c> role, the
/// engine with its content-safety classifier, health probes and observability.
/// </summary>
public static class GuardrailHosting
{
    /// <summary>Role a caller needs to inspect.</summary>
    public const string InspectRole = "Guardrail.Inspect";

    /// <summary>Authorization policy name.</summary>
    public const string InspectPolicy = "guardrail.inspect";

    /// <summary>
    /// Adds the service's dependencies.
    /// </summary>
    /// <param name="builder">Application builder.</param>
    /// <returns>The builder.</returns>
    public static WebApplicationBuilder AddGuardrailService(this WebApplicationBuilder builder)
    {
        builder.Configuration.AddPlatformSources();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
        var services = builder.Services;
        var configuration = builder.Configuration;
        var options = configuration.GetSection(GuardrailServiceOptions.SectionName).Get<GuardrailServiceOptions>() ?? new GuardrailServiceOptions();
        services.AddPlatformOpenApi("GatewayGovernance Guardrail API",
            "Central content inspection for the MCP and LLM gateways (ADR-0015 service mode): detects regulated data, secrets and unsafe content and returns allow, redact or block.");

        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = options.MaxRequestBytes);
        services.AddSingleton(new DetectorCatalog(options.CustomPacks.Select(p => new CustomPack(p.Id, p.Patterns))));
        if (options.PresidioEndpoint is { Length: > 0 } presidio)
        {
            services.AddHttpClient<IEntityRecognizer, PresidioEntityRecognizer>(client => client.BaseAddress = new Uri(presidio.TrimEnd('/') + "/"));
        }
        else
        {
            services.AddSingleton<IEntityRecognizer, NoEntityRecognizer>();
        }

        services.AddSingleton(new GuardrailSettings(options.DefaultPacks, options.Actions, options.DefaultAction));
        services.AddSafetyClassifier(options);
        services.AddSingleton<GuardrailEngine>();

        var auth = configuration.GetSection("Authentication");
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
        {
            jwt.Authority = auth["Authority"];
            jwt.Audience = auth["Audience"];
            jwt.RequireHttpsMetadata = auth.GetValue("RequireHttpsMetadata", true);
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters.RoleClaimType = "roles";
        });
        services.AddAuthorizationBuilder().AddPolicy(InspectPolicy, policy => policy.RequireRole(InspectRole));
        services.AddHealthChecks();
        services.AddPlatformObservability(configuration, "guardrail");
        return builder;
    }

    /// <summary>
    /// Adds the content-safety classifier: the built-in and configured rules, plus the model-based classifier when an
    /// endpoint is set.
    /// </summary>
    private static void AddSafetyClassifier(this IServiceCollection services, GuardrailServiceOptions options)
    {
        var rules = new RuleSafetyClassifier(options.SafetyRules);
        if (options.SafetyClassifier.Endpoint is not { Length: > 0 } endpoint)
        {
            services.AddSingleton<IContentSafetyClassifier>(rules);
            return;
        }

        const string client = "content-safety";
        services.AddHttpClient(client, http =>
        {
            http.BaseAddress = new Uri(endpoint);
            http.Timeout = options.SafetyClassifier.Timeout;
        });
        services.AddSingleton<IContentSafetyClassifier>(provider => new CompositeSafetyClassifier(
        [
            rules,
            new HttpSafetyClassifier(provider.GetRequiredService<IHttpClientFactory>().CreateClient(client), options.SafetyClassifier.Categories ?? ContentSafety.Categories),
        ]));
    }

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Application.</param>
    /// <returns>The application.</returns>
    public static WebApplication UseGuardrailService(this WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/readyz").AllowAnonymous();
        app.MapPost("/v1/inspect", InspectAsync).RequireAuthorization(InspectPolicy).WithTags("Inspection")
            .WithSummary("Inspect content segments")
            .WithDescription("Runs the requested detector packs and safety categories over the segments and returns content-free findings with their configured actions. Requires the Guardrail.Inspect role.")
            .Accepts<Platform.Guardrail.Contract.GuardrailRequestV1>("application/json")
            .Produces<Platform.Guardrail.Contract.GuardrailVerdictV1>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        app.MapPlatformOpenApi(app.Configuration);
        return app;
    }

    /// <summary>
    /// Inspects a v1 request. Malformed requests are refused with 400; the reply never contains the text.
    /// </summary>
    private static async Task<IResult> InspectAsync(HttpRequest http, GuardrailEngine engine, CancellationToken cancellationToken)
    {
        GuardrailRequestV1? request;
        try
        {
            request = await http.ReadFromJsonAsync<GuardrailRequestV1>(JsonSerializerOptions.Web, cancellationToken);
        }
        catch (JsonException)
        {
            return TypedResults.BadRequest();
        }

        if (request?.Segments is not { Count: > 0 } || string.IsNullOrWhiteSpace(request.TraceId)) return TypedResults.BadRequest();
        return TypedResults.Ok(await engine.InspectAsync(request, cancellationToken));
    }
}
