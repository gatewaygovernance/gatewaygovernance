using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace Platform.Configuration;

/// <summary>
/// The configuration sources every platform service supports beyond appsettings and environment variables:
/// version-controlled YAML (<c>ConfigDirectory</c>, MG-F06) and Key Vault secrets mounted by the CSI driver
/// (<c>SecretsDirectory</c>, key-per-file: a file named <c>State__RedisConnectionString</c> becomes that key).
/// </summary>
public static class PlatformConfigurationSources
{
    /// <summary>Setting naming a directory of YAML configuration files.</summary>
    public const string ConfigDirectorySetting = "ConfigDirectory";

    /// <summary>
    /// Setting giving how often the YAML directory is re-read (e.g. <c>00:00:30</c>); unset reads it once. Only services
    /// that apply configuration changes live, such as LLM routing (LG-F03), set it.
    /// </summary>
    public const string ConfigReloadIntervalSetting = "ConfigReloadInterval";

    /// <summary>Setting naming the directory where secrets are mounted.</summary>
    public const string SecretsDirectorySetting = "SecretsDirectory";

    /// <summary>
    /// Adds the YAML and secrets sources when their directories are configured.
    /// </summary>
    /// <param name="configuration">The application's configuration manager.</param>
    /// <returns>The configuration manager for chaining.</returns>
    public static IConfigurationManager AddPlatformSources(this IConfigurationManager configuration)
    {
        if (configuration[ConfigDirectorySetting] is { Length: > 0 } configDirectory)
        {
            configuration.AddYamlDirectory(configDirectory, configuration.GetValue<TimeSpan?>(ConfigReloadIntervalSetting) is { } interval && interval > TimeSpan.Zero ? interval : null);
        }
        if (configuration[SecretsDirectorySetting] is { Length: > 0 } secretsDirectory)
        {
            configuration.AddKeyPerFile(source =>
            {
                source.FileProvider = new PhysicalFileProvider(secretsDirectory);
                source.Optional = false;
                source.IgnoreCondition = name => !name.Contains("__", StringComparison.Ordinal);
            });
        }

        return configuration;
    }
}
