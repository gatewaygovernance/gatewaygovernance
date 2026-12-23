using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Platform.Controls.Loading;
using Platform.Controls.Model;
using Platform.Controls.Reporting;

namespace Platform.Controls.Hosting;

/// <summary>
/// The component a process hosts, for finding and checking its controls file.
/// </summary>
/// <param name="Name">Component name (<c>mcp-gateway</c>, <c>registry</c>).</param>
public sealed record ControlsComponent(string Name);

/// <summary>
/// Reads and validates the component's controls from options, configuration and the registered definitions. Used at
/// startup and by <c>--validate-controls</c>, so both apply the same checks.
/// </summary>
/// <param name="component">Hosted component.</param>
/// <param name="definitions">Registered controls.</param>
/// <param name="options">Controls options.</param>
/// <param name="configuration">Application configuration (deprecated settings).</param>
/// <param name="environment">Host environment.</param>
/// <param name="clock">Clock.</param>
/// <param name="integrations">Configured optional dependencies, reported with the controls.</param>
/// <param name="verifiers">Exception approval sources; with one, exceptions apply only once confirmed.</param>
public sealed class ControlsLoader(
    ControlsComponent component,
    IEnumerable<ControlDefinition> definitions,
    IOptions<ControlsOptions> options,
    IConfiguration configuration,
    IHostEnvironment environment,
    TimeProvider clock,
    IEnumerable<ComponentIntegrations> integrations,
    IEnumerable<IControlExceptionVerifier> verifiers)
{
    /// <summary>
    /// Validates the controls.
    /// </summary>
    /// <param name="path">Controls file or directory to validate instead of the configured one.</param>
    /// <returns>The outcome, with the set when valid.</returns>
    public ControlsValidation Validate(string? path = null)
    {
        var settings = options.Value;
        var errors = new List<string>();
        var registered = definitions.ToList();
        foreach (var duplicate in registered.GroupBy(d => d.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            errors.Add($"Control '{duplicate.Key}' is registered more than once.");
        }

        ControlsFile? file = null;
        var filePath = path ?? settings.File;
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            try
            {
                file = ControlsFile.Read(filePath, component.Name);
            }
            catch (ControlsConfigurationException ex)
            {
                errors.AddRange(ex.Errors);
            }
        }

        var profileIds = (file?.Document.Profiles ?? []).Concat(settings.Profiles).Distinct(StringComparer.Ordinal).ToList();
        var profiles = ProfileControlRules.Load(settings.ProfilesDirectory, profileIds, errors);
        if (errors.Count > 0) return new ControlsValidation(null, errors, []);

        var input = new ControlsInput(
            component.Name,
            Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            environment.EnvironmentName,
            environment.IsDevelopment(),
            registered,
            file,
            configuration,
            profiles,
            settings.MaxExceptionDays,
            clock.GetUtcNow(),
            integrations.SelectMany(i => i.Choices).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal),
            verifiers.Any(v => v.IsEnabled));
        return ControlSetBuilder.Build(input, clock);
    }

    /// <summary>
    /// Validates the controls and returns the set.
    /// </summary>
    /// <returns>The component's controls.</returns>
    /// <exception cref="ControlsConfigurationException">When the controls are invalid.</exception>
    public ControlSet Load()
    {
        var result = Validate();
        return result.Set ?? throw new ControlsConfigurationException(result.Errors);
    }
}
