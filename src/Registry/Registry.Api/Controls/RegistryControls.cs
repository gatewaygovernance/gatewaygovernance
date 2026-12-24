using Platform.Controls.Catalog;
using Microsoft.Extensions.Options;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.Controls.Reporting;
using Registry.Api.Hosting;
using Registry.Api.Application.Catalog;
using Registry.Infrastructure.Catalog;
using Registry.Infrastructure.Compliance;
using Registry.Infrastructure.Reconciliation;

namespace Registry.Api.Controls;

/// <summary>
/// The registry's control ids, definitions and registration (ADR-0011). Modes come from the registry's controls file,
/// <c>controls/registry.yaml</c>; agent overrides are keyed by the agent's external key.
/// </summary>
public static class RegistryControls
{
    /// <summary>Component name; the controls file is <c>{Component}.yaml</c>.</summary>
    public const string Component = "registry";

    /// <summary>admin-mfa: people prove MFA for changes, approvals, reviews and audit reads.</summary>
    public const string ChangeMfa = ControlKeys.AdminMfa;

    /// <summary>nonprod-data: identities outside production receive no grants over regulated data.</summary>
    public const string NonProductionRegulatedData = ControlKeys.NonProductionData;

    /// <summary>agent-class: an agent's class is assigned by its creation path.</summary>
    public const string AgentClassByCreationPath = ControlKeys.AgentClass;

    /// <summary>pipeline-only-config: configuration (catalog, contracts, imports) changes only through the GitOps pipeline.</summary>
    public const string PipelineOnlyConfig = ControlKeys.PipelineOnlyConfig;

    /// <summary>class-limits: enterprise agents stay inside their class (no regulated data, external personas, writing tools, non-catalog connectors, tier above 2).</summary>
    public const string ClassCrossing = ControlKeys.ClassLimits;

    /// <summary>class-limits on registration, import and contract approval, overridable per agent.</summary>
    public static ControlDefinition ClassCrossingDefinition { get; } = new(
        ClassCrossing, "Enterprise agents stay inside their class", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>tool-metadata: every tool declares whether it writes, its required scope and its data classes (ADR-0013).</summary>
    public const string ToolMetadataRequired = ControlKeys.ToolMetadata;

    /// <summary>approved-agent-stack: agent runtimes are built on an approved agent SDK (ADR-0016).</summary>
    public const string AgentRuntime = ControlKeys.ApprovedAgentStack;

    /// <summary>approved-agent-stack at activation, audit by default while agent teams declare runtimes, overridable per agent.</summary>
    public static ControlDefinition AgentRuntimeDefinition { get; } = new(
        AgentRuntime, "Agents run an approved agent SDK", SupportsAudit: true, [ControlTargetKinds.Agents])
    {
        DefaultMode = ControlMode.Audit,
    };

    /// <summary>approved-server-stack: servers are built on the approved stack (ADR-0013).</summary>
    public const string ApprovedStack = ControlKeys.ApprovedServerStack;

    /// <summary>manifest-signature: server manifests are signed by a trusted build key (ADR-0013).</summary>
    public const string ManifestSignature = ControlKeys.ManifestSignature;

    /// <summary>approved-server-stack at activation and in the effective policy, overridable per server (a deviation is an exception for it).</summary>
    public static ControlDefinition ApprovedStackDefinition { get; } = new(
        ApprovedStack, "Servers run the approved SDK, scaffold and protocol", SupportsAudit: true, [ControlTargetKinds.Servers]);

    /// <summary>manifest-signature, audit by default while build pipelines adopt signing.</summary>
    public static ControlDefinition ManifestSignatureDefinition { get; } = new(
        ManifestSignature, "Server manifests are signed by a trusted build key", SupportsAudit: true, [ControlTargetKinds.Servers])
    {
        DefaultMode = ControlMode.Audit,
    };

    /// <summary>tool-metadata on server registration, overridable per server.</summary>
    public static ControlDefinition ToolMetadataDefinition { get; } = new(
        ToolMetadataRequired, "Tools declare writes, scope and data classes", SupportsAudit: true, [ControlTargetKinds.Servers]);

    /// <summary>
    /// pipeline-only-config. Audit lets an editor or administrator change configuration directly, with a warning; off allows it
    /// silently. The deprecated <c>Registry:RequirePipelineForConfig: false</c> still turns it off, with a warning.
    /// </summary>
    public static ControlDefinition PipelineOnlyConfigDefinition { get; } = new(PipelineOnlyConfig, "Configuration changes only through the pipeline", SupportsAudit: true, [])
    {
        Legacy = configuration =>
        {
            var setting = $"{RegistryOptions.SectionName}:{nameof(RegistryOptions.RequirePipelineForConfig)}";
            return configuration.GetValue(setting, true) ? [] : [new LegacyMode(setting, ControlMode.Off)];
        },
    };

    /// <summary>admin-mfa. The deprecated <c>Registry:RequireMfa: false</c> still turns it off, with a warning.</summary>
    public static ControlDefinition ChangeMfaDefinition { get; } = new(ChangeMfa, "People prove MFA for registry changes", SupportsAudit: true, [])
    {
        Legacy = configuration =>
        {
            var setting = $"{RegistryOptions.SectionName}:{nameof(RegistryOptions.RequireMfa)}";
            return configuration.GetValue(setting, true) ? [] : [new LegacyMode(setting, ControlMode.Off)];
        },
    };

    /// <summary>nonprod-data in the effective policy, overridable per agent.</summary>
    public static ControlDefinition NonProductionRegulatedDataDefinition { get; } = new(
        NonProductionRegulatedData, "No regulated grants for identities outside production", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>directory-reconciliation in reconciliation, overridable per agent: audit reports the would-be suspension only.</summary>
    public static ControlDefinition BoundaryEnforcementDefinition { get; } = new(
        ReconciliationControls.BoundaryEnforcement, "Identities whose directory principal contradicts the registry are suspended", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>agent-class on registration and import, overridable per agent.</summary>
    public static ControlDefinition AgentClassDefinition { get; } = new(
        AgentClassByCreationPath, "Agent class follows the creation path", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>
    /// Adds the registry's controls. The registry's active compliance profiles apply to its controls too, so the
    /// profile directory and ids default to the <c>ComplianceProfiles</c> settings.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddRegistryControls(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPlatformControls(configuration, Component, options =>
        {
            var compliance = configuration.GetSection(ComplianceProfileOptions.SectionName).Get<ComplianceProfileOptions>() ?? new ComplianceProfileOptions();
            options.ProfilesDirectory ??= compliance.Directory;
            options.Profiles.AddRange(compliance.Active.Except(options.Profiles, StringComparer.Ordinal));
        });
        services.AddControl(ChangeMfaDefinition);
        services.AddControl(NonProductionRegulatedDataDefinition);
        services.AddControl(AgentClassDefinition);
        services.AddControl(BoundaryEnforcementDefinition);

        services.AddControl(PipelineOnlyConfigDefinition);
        services.AddControl(ToolMetadataDefinition);
        services.AddControl(ClassCrossingDefinition);
        services.AddSingleton<ClassCrossingControl>();
        services.AddControl(ApprovedStackDefinition);
        services.AddControl(ManifestSignatureDefinition);
        services.AddControl(AgentRuntimeDefinition);
        services.Configure<CatalogOptions>(configuration.GetSection(CatalogOptions.SectionName));
        services.AddSingleton(provider => new ApprovedStackSource(ApprovedStackLoader.Load(provider.GetRequiredService<IOptions<CatalogOptions>>().Value.ApprovedStackPath)));
        services.AddSingleton<ManifestSignatureVerifier>();
        services.AddHostedService<CatalogConformanceStartupCheck>();
        services.AddSingleton<StackConformanceControl>();
        services.AddSingleton<AgentClassControl>();
        services.AddSingleton<ToolMetadataControl>();
        services.AddSingleton<IControlsReportPublisher, ControlsAuditTrailPublisher>();
        services.AddSingleton<IControlExceptionVerifier, RegistryExceptionVerifier>();
        return services;
    }
}
