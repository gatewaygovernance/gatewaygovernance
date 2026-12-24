using Gateway.Core.Controls;
using Gateway.Core.Inspection;
using Gateway.Inspection.Claims;
using Gateway.Inspection.Hooks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.Controls.Reporting;
using Platform.Guardrail.Detectors;
using Platform.Identity;

namespace Gateway.Inspection;

/// <summary>
/// Registers response-path inspection: detector catalog, hooks (sensitive data, prompt injection, guardrail) and the
/// result inspector, plus token claim screening with the same detectors. Additional <see cref="IInspectionHook"/>
/// registrations run too.
/// </summary>
public static class GatewayInspectionServiceCollectionExtensions
{
    /// <summary>
    /// Adds inspection services.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayInspection(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<InspectionOptions>()
            .Bind(configuration.GetSection(InspectionOptions.SectionName))
            .Validate(Validate, "Inspection settings are invalid: SampleRate must be 0-1, MaxInspectedCharacters positive, and a guardrail endpoint must be HTTPS with a Scope.")
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<InspectionOptions>, InspectionPolicyValidator>();
        services.AddSingleton<IControlsWarningSource, SuppressionExpiryWarnings>();
        services.TryAddKeyedSingleton<Azure.Core.TokenCredential>(GuardrailInspectionHook.ClientName, (_, _) => new Azure.Identity.DefaultAzureCredential());
        services.AddTransient<GuardrailTokenHandler>();
        services.AddHttpClient(GuardrailInspectionHook.ClientName).AddHttpMessageHandler<GuardrailTokenHandler>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<InspectionOptions>>().Value.DetectorCatalog());
        services.AddSingleton<IInspectionHook, SensitiveDataInspectionHook>();
        services.AddSingleton<IInspectionHook, PromptInjectionInspectionHook>();
        services.AddSingleton<IInspectionHook, GuardrailInspectionHook>();
        services.AddControl(ResultInspectionControl);
        services.AddSingleton<ResultInspector>();
        services.AddControl<TokenClaimOptions>(TokenClaimControl);
        services.AddSingleton<ITokenClaimScreen, DetectorTokenClaimScreen>();
        return services;
    }

    /// <summary>
    /// token-claim-screening, overridable per issuing identity provider, with <see cref="TokenClaimOptions"/> as its settings. The
    /// deprecated <c>Inspection:TokenClaims:Enabled: false</c> still turns it off, with a warning.
    /// </summary>
    public static ControlDefinition TokenClaimControl { get; } = new(
        GatewayControls.TokenClaimScreening, "No sensitive data in token claims", SupportsAudit: true, [ControlTargetKinds.Providers])
    {
        Legacy = configuration =>
        {
            var setting = $"{InspectionOptions.SectionName}:{nameof(InspectionOptions.TokenClaims)}:{nameof(TokenClaimOptions.Enabled)}";
            return configuration.GetValue(setting, true) ? [] : [new LegacyMode(setting, ControlMode.Off)];
        },
    };

    /// <summary>
    /// result-inspection, per server (and floored per agent by policy). Audit keeps every finding as a flag, so
    /// nothing is blocked or redacted; off skips inspection. Detector modes stay settings of the profiles and catalog.
    /// </summary>
    public static ControlDefinition ResultInspectionControl { get; } = new(
        GatewayControls.ResultInspection, "Results are inspected for sensitive data and injection", SupportsAudit: true, [ControlTargetKinds.Servers]);

    /// <summary>
    /// Validates inspection settings (fail fast at startup).
    /// </summary>
    private static bool Validate(InspectionOptions options) =>
        options.SampleRate is >= 0 and <= 1
        && options.MaxInspectedCharacters > 0
        && (string.IsNullOrEmpty(options.Guardrail.Endpoint)
            || (Uri.TryCreate(options.Guardrail.Endpoint, UriKind.Absolute, out var endpoint) && endpoint.Scheme == Uri.UriSchemeHttps
                && !string.IsNullOrWhiteSpace(options.Guardrail.Scope)));
}
