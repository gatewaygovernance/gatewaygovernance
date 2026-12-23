using System.Security.Cryptography;
using System.Text;

namespace Registry.Infrastructure.Auditing;

/// <summary>
/// Computes the SHA-256 hash chain that makes tampering with the audit trail detectable. Each event's hash covers
/// its own fields plus the previous event's hash.
/// </summary>
public static class AuditHasher
{
    /// <summary>
    /// The previous-hash value of the first event in the chain.
    /// </summary>
    public const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";

    private const char Separator = '\u001F';

    /// <summary>
    /// Computes an event hash from its canonical field representation.
    /// </summary>
    /// <param name="previousHash">Hash of the preceding event (or <see cref="GenesisHash"/>).</param>
    /// <param name="occurredAt">Event time, already truncated to microseconds.</param>
    /// <param name="actorId">Actor identity.</param>
    /// <param name="action">Action name.</param>
    /// <param name="entityType">Aggregate type.</param>
    /// <param name="entityId">Aggregate id.</param>
    /// <param name="before">Snapshot before the change.</param>
    /// <param name="after">Snapshot after the change.</param>
    /// <returns>Lower-case hex SHA-256 digest.</returns>
    public static string Compute(
        string previousHash,
        DateTimeOffset occurredAt,
        string actorId,
        string action,
        string entityType,
        string entityId,
        string? before,
        string? after)
    {
        var canonical = string.Join(
            Separator,
            previousHash,
            occurredAt.UtcDateTime.ToString("O"),
            actorId,
            action,
            entityType,
            entityId,
            before ?? string.Empty,
            after ?? string.Empty);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>
    /// Truncates a timestamp to PostgreSQL's microsecond precision so the stored value hashes identically when re-read.
    /// </summary>
    /// <param name="value">Timestamp to truncate.</param>
    /// <returns>The UTC timestamp with sub-microsecond ticks removed.</returns>
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}
