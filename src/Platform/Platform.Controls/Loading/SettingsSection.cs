using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Platform.Controls.Loading;

/// <summary>
/// Turns a control entry's <c>settings</c> map into configuration, so settings bind with the standard binder exactly as
/// they would from an options section.
/// </summary>
public static class SettingsSection
{
    /// <summary>
    /// Builds configuration from parsed YAML settings.
    /// </summary>
    /// <param name="settings">Settings as parsed (nested maps, lists and scalars).</param>
    /// <returns>The settings as configuration.</returns>
    public static IConfiguration From(IReadOnlyDictionary<string, object?> settings)
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings) Flatten(key, value, data);
        return new ConfigurationBuilder().AddInMemoryCollection(data).Build();
    }

    /// <summary>
    /// Binds settings to a new instance of a type, rejecting keys the type does not have.
    /// </summary>
    /// <param name="settings">Settings configuration.</param>
    /// <param name="type">Settings type (needs a parameterless constructor).</param>
    /// <returns>The bound instance.</returns>
    /// <exception cref="InvalidOperationException">When a key is unknown or a value does not convert.</exception>
    public static object Bind(IConfiguration settings, Type type)
    {
        var instance = Activator.CreateInstance(type) ?? throw new InvalidOperationException($"Cannot create settings type {type.Name}.");
        settings.Bind(instance, o => o.ErrorOnUnknownConfiguration = true);
        return instance;
    }

    /// <summary>
    /// Writes a value under its configuration path.
    /// </summary>
    private static void Flatten(string path, object? value, Dictionary<string, string?> data)
    {
        switch (value)
        {
            case IDictionary<object, object?> map:
                foreach (var (key, child) in map) Flatten(ConfigurationPath.Combine(path, Convert.ToString(key, CultureInfo.InvariantCulture) ?? string.Empty), child, data);
                break;
            case IList<object?> list:
                for (var i = 0; i < list.Count; i++) Flatten(ConfigurationPath.Combine(path, i.ToString(CultureInfo.InvariantCulture)), list[i], data);
                break;
            default:
                data[path] = Convert.ToString(value, CultureInfo.InvariantCulture);
                break;
        }
    }
}
