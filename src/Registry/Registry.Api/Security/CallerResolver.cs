using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Security;

/// <summary>
/// Matches the caller to their person record, by the immutable subject the identity provider issues
/// (<see cref="ClaimsPrincipalExtensions.ActorId"/>). Used for the sponsor view and for separation of duties between a
/// sponsor and an approver. Email is never used, because it can be reassigned.
/// </summary>
/// <param name="db">Registry database context.</param>
public sealed class CallerResolver(RegistryDbContext db)
{
    /// <summary>
    /// Returns the caller's person record id, if exactly one carries their subject (a departed person still matches).
    /// Two records with the same subject resolve to none, so separation-of-duties checks fail closed.
    /// </summary>
    /// <param name="user">Caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The person id, or <c>null</c>.</returns>
    public async Task<Guid?> PersonIdAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (user.ActorId() is not { } subject) return null;
        var matches = await db.Persons.AsNoTracking()
            .Where(p => p.IdentityProviderSubject == subject)
            .Select(p => p.Id)
            .Take(2)
            .ToListAsync(cancellationToken);
        return matches.Count == 1 ? matches[0] : null;
    }
}
