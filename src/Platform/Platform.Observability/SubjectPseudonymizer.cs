using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platform.Observability;

/// <summary>
/// Turns subjects into stable pseudonyms for telemetry (ADR-0014 decision 2): a keyed HMAC-SHA256, truncated to
/// 16 bytes of hex. Without a key there is no pseudonym, and the raw subject is never emitted either way.
/// </summary>
public sealed class SubjectPseudonymizer
{
    private readonly byte[]? _key;

    /// <summary>
    /// Creates the pseudonymizer.
    /// </summary>
    /// <param name="options">Telemetry settings.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="InvalidOperationException">When a key is configured but shorter than <see cref="TelemetryOptions.MinKeyBytes"/>.</exception>
    public SubjectPseudonymizer(IOptions<TelemetryOptions> options, ILogger<SubjectPseudonymizer> logger)
    {
        if (options.Value.SubjectHmacKey is not { Length: > 0 } key)
        {
            logger.LogWarning("Telemetry:SubjectHmacKey is not set; subjects are omitted from telemetry.");
            return;
        }

        _key = Encoding.UTF8.GetBytes(key);
        if (_key.Length < TelemetryOptions.MinKeyBytes)
        {
            throw new InvalidOperationException($"Telemetry:SubjectHmacKey must be at least {TelemetryOptions.MinKeyBytes} bytes.");
        }
    }

    /// <summary>
    /// Returns the pseudonym of a subject.
    /// </summary>
    /// <param name="provider">Identity provider id (pseudonyms differ per provider).</param>
    /// <param name="subject">Subject.</param>
    /// <returns>32 hex characters, or <c>null</c> without a key or subject.</returns>
    public string? Pseudonym(string? provider, string? subject)
    {
        if (_key is null || subject is null) return null;
        var hash = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{provider}\n{subject}"));
        return Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }
}
