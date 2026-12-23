using Registry.Infrastructure.Auditing;

namespace Registry.UnitTests.Auditing;

/// <summary>
/// Hash-chain properties the audit trail's tamper evidence depends on.
/// </summary>
public sealed class AuditHasherTests
{
    private static readonly DateTimeOffset At = AuditHasher.TruncateToMicroseconds(DateTimeOffset.Parse("2026-10-05T12:00:00.1234567Z"));

    /// <summary>The same inputs always produce the same hash.</summary>
    [Fact]
    public void Hash_IsDeterministic() =>
        Assert.Equal(Hash(after: "{\"a\":1}"), Hash(after: "{\"a\":1}"));

    /// <summary>Changing any stored field changes the hash.</summary>
    [Fact]
    public void Hash_ChangesWhenContentChanges() =>
        Assert.NotEqual(Hash(after: "{\"a\":1}"), Hash(after: "{\"a\":2}"));

    /// <summary>Changing the previous link changes the hash, so events cannot be reordered or removed silently.</summary>
    [Fact]
    public void Hash_DependsOnPreviousHash() =>
        Assert.NotEqual(Hash(previous: AuditHasher.GenesisHash), Hash(previous: new string('1', 64)));

    /// <summary>Timestamps are truncated to PostgreSQL microsecond precision so re-read values hash identically.</summary>
    [Fact]
    public void Truncate_RemovesSubMicrosecondTicks() =>
        Assert.Equal(0, At.UtcTicks % 10);

    /// <summary>A recreated event verifies against its stored hash.</summary>
    [Fact]
    public void Event_VerifiesItsOwnHash()
    {
        var auditEvent = AuditEvent.Create(At, "actor", "created", "Agent", "id-1", null, "{}", AuditHasher.GenesisHash);

        Assert.Equal(auditEvent.Hash, auditEvent.ComputeExpectedHash());
    }

    /// <summary>
    /// Computes a hash with defaults for every field except those supplied.
    /// </summary>
    private static string Hash(string? previous = null, string? after = null) =>
        AuditHasher.Compute(previous ?? AuditHasher.GenesisHash, At, "actor", "updated", "Agent", "id-1", null, after);
}
