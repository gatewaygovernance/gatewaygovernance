using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Gateway.Core.Errors;
using Gateway.Core.Forwarding;
using Microsoft.Extensions.Options;

namespace Gateway.Identity.Forwarding.Secrets;

/// <summary>
/// Reads injected credentials from files the cluster's secret sync mounts from the platform secret store, so the gateway
/// image carries no secret-store SDK (SC-N01). Values are cached in memory for <see cref="SecretStoreOptions.RefreshInterval"/>
/// and never written anywhere. A missing, empty or unreadable secret fails closed.
/// </summary>
/// <param name="options">Store settings.</param>
/// <param name="clock">Time source.</param>
public sealed partial class MountedSecretStore(IOptions<SecretStoreOptions> options, TimeProvider clock) : ISecretStore
{
    private readonly ConcurrentDictionary<string, (string Value, DateTimeOffset ReadAt)> _cache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<string> GetAsync(string secretRef, CancellationToken cancellationToken)
    {
        if (!SecretRefPattern().IsMatch(secretRef)) throw Unavailable(secretRef);

        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(secretRef, out var cached) && now - cached.ReadAt < options.Value.RefreshInterval) return cached.Value;

        var value = await ReadAsync(secretRef, cancellationToken);
        if (value is null)
        {
            _cache.TryRemove(secretRef, out _);
            throw Unavailable(secretRef);
        }

        _cache[secretRef] = (value, now);
        return value;
    }

    /// <summary>
    /// Reads and trims the secret file; <c>null</c> when it is missing, unreadable or empty.
    /// </summary>
    private async Task<string?> ReadAsync(string secretRef, CancellationToken cancellationToken)
    {
        try
        {
            var value = (await File.ReadAllTextAsync(Path.Combine(options.Value.SecretsDirectory, secretRef), cancellationToken)).Trim();
            return value.Length == 0 ? null : value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The refusal when a secret cannot be produced (names the reference, never a value).
    /// </summary>
    private static GatewayRejection Unavailable(string secretRef) =>
        GatewayRejection.Unavailable(GatewayReasons.CredentialInjectionFailed, $"The credential '{secretRef}' for the backend is unavailable.");

    /// <summary>Secret references as the registry accepts them: a slug naming one file, never a path.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,126}$")]
    private static partial Regex SecretRefPattern();
}
