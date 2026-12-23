using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// Settings for the lifecycle sweep (<c>Lifecycle</c> section).
/// </summary>
public sealed class LifecycleOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Lifecycle";

    /// <summary>Whether the sweep runs on a timer. Default on; <c>POST /v1/lifecycle/sweeps</c> runs it on demand either way.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Time between sweeps.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// Runs <see cref="LifecycleSweep"/> on a timer (LC-04). A failed pass is logged and retried at the next interval;
/// the <c>registry.lifecycle.lapsed_active</c> gauge rises while passes keep failing, which is the job-health alert.
/// </summary>
/// <param name="scopes">Scope factory.</param>
/// <param name="options">Sweep settings.</param>
/// <param name="logger">Logger.</param>
public sealed class LifecycleSweepService(IServiceScopeFactory scopes, IOptions<LifecycleOptions> options, ILogger<LifecycleSweepService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;

        using var timer = new PeriodicTimer(options.Value.Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<LifecycleSweep>().RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The lifecycle sweep failed; it runs again at the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>
/// Registers the lifecycle services.
/// </summary>
public static class LifecycleServiceCollectionExtensions
{
    /// <summary>Provisioner adapter setting (<c>Registry:Provisioning:Adapter</c>).</summary>
    public const string AdapterKey = "Registry:Provisioning:Adapter";

    /// <summary>
    /// Adds the provisioner, retirement, sweep and the sweep timer. The adapter defaults to <c>external</c>; a plugin
    /// registers its own <see cref="IIdentityProvisioner"/> first. Naming an adapter nothing registered fails startup,
    /// so a typo cannot silently leave credentials unrevoked.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddLifecycle(this IServiceCollection services, IConfiguration configuration)
    {
        var adapter = configuration[AdapterKey] ?? ExternalIdentityProvisioner.AdapterName;
        if (adapter == ExternalIdentityProvisioner.AdapterName) services.TryAddSingleton<IIdentityProvisioner, ExternalIdentityProvisioner>();
        services.AddHostedService(provider => new ProvisionerCheck(provider.GetService<IIdentityProvisioner>(), adapter));

        services.Configure<LifecycleOptions>(configuration.GetSection(LifecycleOptions.SectionName));
        services.AddScoped<CredentialRevoker>();
        services.AddScoped<AgentGrantsQuery>();
        services.AddScoped<RetirementProcess>();
        services.AddScoped<LifecycleSweep>();
        services.AddHostedService<LifecycleSweepService>();
        services.Configure<DeparturePollOptions>(configuration.GetSection(DeparturePollOptions.SectionName));
        services.AddScoped<SponsorDeparture>();
        services.AddScoped<DeparturePoll>();
        services.AddHostedService<DeparturePollService>();
        return services;
    }

    /// <summary>
    /// Fails startup when the configured adapter is not the registered one.
    /// </summary>
    /// <param name="provisioner">Registered provisioner.</param>
    /// <param name="adapter">Configured adapter name.</param>
    private sealed class ProvisionerCheck(IIdentityProvisioner? provisioner, string adapter) : IHostedService
    {
        /// <inheritdoc />
        public Task StartAsync(CancellationToken cancellationToken) =>
            provisioner?.Name == adapter
                ? Task.CompletedTask
                : throw new InvalidOperationException($"{AdapterKey} is '{adapter}', but the registered identity provisioner is '{provisioner?.Name ?? "none"}'.");

        /// <inheritdoc />
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
