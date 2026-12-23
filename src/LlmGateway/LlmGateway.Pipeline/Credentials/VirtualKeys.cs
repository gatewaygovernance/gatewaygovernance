using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Platform.Policy;
using Platform.Policy.Client;
using Platform.Policy.Client.Auth;

namespace LlmGateway.Pipeline.Credentials;

/// <summary>
/// Checks virtual keys (ADR-0017 decision 4).
/// </summary>
public interface IVirtualKeyValidator
{
    /// <summary>
    /// Introspects a presented key.
    /// </summary>
    /// <param name="key">The presented key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result; inactive for any key that may not be used.</returns>
    /// <exception cref="CredentialUnavailableException">When the source cannot be reached.</exception>
    Task<CredentialIntrospection> IntrospectAsync(string key, CancellationToken cancellationToken);
}

/// <summary>
/// Raised when keys cannot be checked; the gateway fails closed.
/// </summary>
/// <param name="message">Message.</param>
/// <param name="inner">Underlying failure.</param>
public sealed class CredentialUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Virtual key helpers.
/// </summary>
public static class VirtualKey
{
    /// <summary>Prefix of registry-issued keys.</summary>
    public const string Prefix = "mcpk_";

    /// <summary>
    /// Returns whether a bearer value is a virtual key.
    /// </summary>
    /// <param name="bearer">Bearer value.</param>
    /// <returns><c>true</c> for an <c>mcpk_</c> key.</returns>
    public static bool Is(string bearer) => bearer.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The key's SHA-256, hex: the only form of a key the gateway keeps (cache keys, the key file).
    /// </summary>
    /// <param name="key">Key.</param>
    /// <returns>Lower-case hex.</returns>
    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>
    /// The fingerprint recorded in audit: a hash prefix that identifies a key without revealing it.
    /// </summary>
    /// <param name="key">Key.</param>
    /// <returns><c>sha256:</c> and 16 hex characters.</returns>
    public static string Fingerprint(string key) => "sha256:" + Hash(key)[..16];
}

/// <summary>
/// Introspects keys with the registry (<c>POST /v1/gateway/credentials/introspection</c>).
/// </summary>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="tokens">Registry token source.</param>
public sealed class RegistryVirtualKeyValidator(IHttpClientFactory httpClients, IRegistryTokenSource tokens) : IVirtualKeyValidator
{
    /// <inheritdoc />
    public async Task<CredentialIntrospection> IntrospectAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/gateway/credentials/introspection")
            {
                Content = JsonContent.Create(new CredentialIntrospectionRequest(key), options: RegistryPolicyClient.Json),
            };
            if (await tokens.GetTokenAsync(cancellationToken) is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await httpClients.CreateClient(RegistryPolicyClient.ClientName).SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<CredentialIntrospection>(RegistryPolicyClient.Json, cancellationToken)
                   ?? throw new CredentialUnavailableException("The registry returned an empty introspection result.");
        }
        catch (Exception ex) when (ex is not CredentialUnavailableException && !cancellationToken.IsCancellationRequested)
        {
            throw new CredentialUnavailableException("The registry could not be reached to check a virtual key.", ex);
        }
    }
}

/// <summary>
/// Caches introspection results by the key's SHA-256: an active result for at most 60 seconds (never past the key's
/// expiry) and an inactive one for 10 seconds, so a revoked key stops working within a minute. Failures are not cached.
/// </summary>
/// <param name="inner">Underlying validator.</param>
/// <param name="clock">Clock.</param>
public sealed class CachedVirtualKeyValidator(IVirtualKeyValidator inner, TimeProvider clock) : IVirtualKeyValidator
{
    /// <summary>Longest an active result is trusted.</summary>
    public static readonly TimeSpan ActiveTtl = TimeSpan.FromSeconds(60);

    /// <summary>Longest an inactive result is remembered.</summary>
    public static readonly TimeSpan InactiveTtl = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, (CredentialIntrospection Result, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<CredentialIntrospection> IntrospectAsync(string key, CancellationToken cancellationToken)
    {
        var hash = VirtualKey.Hash(key);
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(hash, out var hit) && now < hit.Until) return hit.Result;

        var result = await inner.IntrospectAsync(key, cancellationToken);
        var until = result.Active ? now + ActiveTtl : now + InactiveTtl;
        if (result.ExpiresAt is { } expires && expires < until) until = expires;
        _cache[hash] = (result, until);
        if (_cache.Count > 10_000) Prune(now);
        return result;
    }

    /// <summary>
    /// Drops expired entries so presenting many random keys cannot grow the cache without bound.
    /// </summary>
    private void Prune(DateTimeOffset now)
    {
        foreach (var (hash, entry) in _cache)
        {
            if (entry.Until <= now) _cache.TryRemove(hash, out _);
        }
    }
}
