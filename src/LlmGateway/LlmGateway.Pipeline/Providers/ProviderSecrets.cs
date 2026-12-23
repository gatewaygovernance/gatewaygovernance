using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace LlmGateway.Pipeline.Providers;

/// <summary>
/// Where provider credentials are mounted (<c>ProviderSecrets</c> section): one file per secret, as the CSI driver
/// mounts Key Vault secrets.
/// </summary>
public sealed class ProviderSecretOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "ProviderSecrets";

    /// <summary>Mount directory.</summary>
    public string Directory { get; set; } = "/mnt/secrets/providers";

    /// <summary>How long a read value is reused before the file is read again (picks up rotation).</summary>
    public TimeSpan RefreshAfter { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Reads provider credentials from mounted files. Values never leave the gateway: they are set on upstream requests
/// only, and never logged.
/// </summary>
/// <param name="options">Mount settings.</param>
/// <param name="clock">Clock.</param>
public sealed class ProviderSecrets(IOptions<ProviderSecretOptions> options, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, (string Value, DateTimeOffset ReadAt)> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns a secret.
    /// </summary>
    /// <param name="name">Secret name (validated at startup to contain no path separators).</param>
    /// <returns>The value, trimmed.</returns>
    /// <exception cref="UpstreamException">When the secret is missing (the binding cannot be used).</exception>
    public string Get(string name)
    {
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(name, out var hit) && now - hit.ReadAt < options.Value.RefreshAfter) return hit.Value;

        var path = Path.Combine(options.Value.Directory, name);
        if (!File.Exists(path)) throw new UpstreamException(UpstreamFailure.Unavailable, $"Provider secret '{name}' is not mounted.");
        var value = File.ReadAllText(path).Trim();
        _cache[name] = (value, now);
        return value;
    }
}
