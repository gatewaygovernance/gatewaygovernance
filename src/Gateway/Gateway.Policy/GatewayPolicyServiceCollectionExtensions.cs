using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Policy.Approval;
using Gateway.Policy.Authorization;
using Gateway.Policy.Caching;
using Gateway.Policy.Enforcement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Alerts;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.Messaging;
using Platform.Policy.Client;
using Platform.Policy.Client.Caching;
using Platform.State;
using Platform.State.Enforcement;

namespace Gateway.Policy;

/// <summary>
/// Registers the policy layer: cached policy provider with event-driven invalidation, enforcement levels, tool
/// authorization and sponsor alerts.
/// </summary>
public static class GatewayPolicyServiceCollectionExtensions
{
    /// <summary>
    /// nonprod-data at the gateway (defence in depth behind the registry's policy builder), overridable per agent external
    /// key. It filters what an agent can see rather than deciding one request, so it has no audit mode.
    /// </summary>
    public static ControlDefinition NonProductionRegulatedDataControl { get; } = new(
        GatewayControls.NonProductionRegulatedData, "No regulated capabilities for identities outside production", SupportsAudit: false, [ControlTargetKinds.Agents]);

    /// <summary>
    /// contract-authorization (default deny), per agent. It can never be off; audit (or a contract's shadow period, with
    /// <c>allowPolicyOverrides</c>) lets an ungranted attested catalog tool through and records the would-be denial.
    /// </summary>
    public static ControlDefinition ContractAuthorizationControl { get; } = new(
        GatewayControls.ContractAuthorization, "Capabilities outside the contract are refused", SupportsAudit: true, [ControlTargetKinds.Agents])
    {
        AllowsOff = false,
        SupportsPolicyOverrides = true,
        LegacyPolicyOverrides = configuration => configuration.GetValue<bool>(GatewayControls.LegacyShadowSwitch) ? GatewayControls.LegacyShadowSwitch : null,
    };

    /// <summary>
    /// write-approval, per agent: calls to writing tools carry the person's approval when the agent's tier requires it.
    /// </summary>
    public static ControlDefinition WriteApprovalControl { get; } = new(
        GatewayControls.WriteApproval, "Writing tools need the person's approval at tiers that require it", SupportsAudit: true, [ControlTargetKinds.Agents]);

    /// <summary>
    /// Adds the policy layer. Requires an <see cref="IPolicySource"/> (the registry client or <see cref="Sources.FilePolicySource"/>) to be registered.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayPolicy(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PolicyCacheOptions>(configuration.GetSection(PolicyCacheOptions.SectionName));
        services.AddStateBacked<IPolicyCacheStore, RedisPolicyCacheStore, InMemoryPolicyCacheStore>();
        services.AddSingleton<RedisEnforcementStore>();
        services.AddSingleton<InMemoryEnforcementStore>();
        services.AddSingleton<IEnforcementStore>(provider => ActivatorUtilities.CreateInstance<PublishingEnforcementStore>(
            provider, StateServiceCollectionExtensions.Resolve<IEnforcementStore, RedisEnforcementStore, InMemoryEnforcementStore>(provider)));
        services.AddStateBacked<IAlertDeduplicator, RedisAlertDeduplicator, InMemoryAlertDeduplicator>();
        services.TryAddSingleton(new PolicyCacheMetrics(GatewayTelemetry.PolicyLookups));
        services.AddSingleton<IPolicyProvider, CachedPolicyProvider>();
        services.AddSingleton<IToolListChangeSignal, ToolListChangeSignal>();
        services.AddSingleton<ISponsorAlertPublisher, MessagingSponsorAlertPublisher>();

        services.AddPlatformMessaging(configuration);
        services.AddIntegrationEventHandler<ContractChangedHandler>();
        services.AddIntegrationEventHandler<AgentStateChangedHandler>();
        services.AddIntegrationEventHandler<CatalogChangedHandler>();

        services.AddControl(NonProductionRegulatedDataControl);
        services.AddControl(ContractAuthorizationControl);
        services.AddSingleton<IGatewayStage, PolicyResolutionStage>();
        services.AddSingleton<IGatewayStage, EnforcementStage>();
        services.AddSingleton<IGatewayStage, ToolAuthorizationStage>();
        services.AddSingleton<IGatewayStage, PromptAndResourceAuthorizationStage>();
        services.AddControl<WriteApprovalSettings>(WriteApprovalControl);
        services.AddSingleton<IGatewayStage, WriteApprovalStage>();
        return services;
    }
}
