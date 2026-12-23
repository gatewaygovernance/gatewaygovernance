using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Controls.Model;

namespace Platform.Controls.Hosting;

/// <summary>
/// Registers the control configuration model (ADR-0011) for a component.
/// </summary>
public static class ControlsServiceCollectionExtensions
{
    /// <summary>
    /// Adds the component's controls: options from <c>Controls</c>, the loader, <see cref="IControls"/>, and the
    /// reporter that validates the file at startup and publishes the effective-controls report.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="component">Component name; the controls file is <c>{component}.yaml</c>.</param>
    /// <param name="configure">Component defaults applied after binding (e.g. its own active profiles).</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddPlatformControls(
        this IServiceCollection services, IConfiguration configuration, string component, Action<ControlsOptions>? configure = null)
    {
        services.Configure<ControlsOptions>(configuration.GetSection(ControlsOptions.SectionName));
        if (configure is not null) services.PostConfigure(configure);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new ControlsComponent(component));
        services.TryAddSingleton<ControlsLoader>();
        services.TryAddSingleton(provider => provider.GetRequiredService<ControlsLoader>().Load());
        services.TryAddSingleton<IControls>(provider => provider.GetRequiredService<ControlSet>());
        services.AddHostedService<ControlsReporter>();
        return services;
    }

    /// <summary>
    /// Registers a control the component implements.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="definition">Control definition.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddControl(this IServiceCollection services, ControlDefinition definition) =>
        services.AddSingleton(definition);

    /// <summary>
    /// Registers a control whose controls-file entry takes settings of type <typeparamref name="TSettings"/>.
    /// </summary>
    /// <typeparam name="TSettings">Settings type, bound from the entry's <c>settings</c>.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <param name="definition">Control definition.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddControl<TSettings>(this IServiceCollection services, ControlDefinition definition)
        where TSettings : class, new() =>
        services.AddSingleton(definition with { SettingsType = typeof(TSettings) });
}
