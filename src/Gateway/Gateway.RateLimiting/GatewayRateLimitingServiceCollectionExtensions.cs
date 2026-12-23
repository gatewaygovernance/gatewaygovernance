using Gateway.Core.Controls;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Controls.Hosting;
using Platform.Controls.Model;
using Platform.State;
using Platform.State.RateLimiting;

namespace Gateway.RateLimiting;

/// <summary>
/// Registers the rate limiting layer.
/// </summary>
public static class GatewayRateLimitingServiceCollectionExtensions
{
    /// <summary>
    /// MG-05 rate ceilings, per agent. Audit (or a contract's shadow period, with <c>allowPolicyOverrides</c>) records
    /// a breach without refusing; off skips the ceilings. An EP-01 throttle always applies.
    /// </summary>
    public static ControlDefinition RateLimitControl { get; } = new(GatewayControls.RateLimits, "Agent and capability rate ceilings", SupportsAudit: true, [ControlTargetKinds.Agents])
    {
        SupportsPolicyOverrides = true,
        LegacyPolicyOverrides = configuration => configuration.GetValue<bool>(GatewayControls.LegacyShadowSwitch) ? GatewayControls.LegacyShadowSwitch : null,
    };

    /// <summary>
    /// Adds rate limiting (Redis or in-memory per <c>State:Store</c>).
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGatewayRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RateLimitOptions>(configuration.GetSection(RateLimitOptions.SectionName));
        services.AddStateBacked<IRateLimiter, RedisRateLimiter, InMemoryRateLimiter>();
        services.AddControl(RateLimitControl);
        services.AddSingleton<IGatewayStage, RateLimitStage>();
        return services;
    }
}
