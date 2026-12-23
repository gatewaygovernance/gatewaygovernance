using Microsoft.EntityFrameworkCore;
using Registry.Infrastructure.Persistence;

namespace Registry.Infrastructure.Auditing;

/// <summary>
/// Outcome of an audit-chain verification.
/// </summary>
/// <param name="Intact">Whether every event verified.</param>
/// <param name="EventsVerified">Number of events checked.</param>
/// <param name="FirstBrokenSequence">First event that failed, or <c>null</c>.</param>
public sealed record AuditVerification(bool Intact, long EventsVerified, long? FirstBrokenSequence);

/// <summary>
/// Walks the audit trail in sequence order, recomputing each hash and checking each link to the previous event.
/// Used by the verification endpoint and after restore drills (RG-O02).
/// </summary>
/// <param name="db">Registry database context.</param>
public sealed class AuditChainVerifier(RegistryDbContext db)
{
    /// <summary>
    /// Verifies the full chain, stopping at the first broken event.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verification outcome.</returns>
    public async Task<AuditVerification> VerifyAsync(CancellationToken cancellationToken)
    {
        var expectedPrevious = AuditHasher.GenesisHash;
        long count = 0;

        await foreach (var auditEvent in db.AuditEvents.AsNoTracking().OrderBy(e => e.Sequence).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            count++;
            if (auditEvent.PreviousHash != expectedPrevious || auditEvent.Hash != auditEvent.ComputeExpectedHash())
            {
                return new AuditVerification(false, count, auditEvent.Sequence);
            }

            expectedPrevious = auditEvent.Hash;
        }

        return new AuditVerification(true, count, null);
    }
}
