using Microsoft.EntityFrameworkCore;
using Platform.Controls.Model;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Controls;

/// <summary>
/// Confirms controls-file exception claims against approved <see cref="Domain.Controls.ControlException"/> records:
/// approved, unexpired, and covering exactly the component, control and target claimed.
/// </summary>
public static class ControlExceptionConfirmation
{
    /// <summary>
    /// Returns the claims an approved record covers.
    /// </summary>
    /// <param name="db">Registry database context.</param>
    /// <param name="claims">Claims to check.</param>
    /// <param name="now">Current time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Confirmed claims.</returns>
    public static async Task<IReadOnlySet<ExceptionClaim>> ConfirmAsync(RegistryDbContext db, IReadOnlyList<ExceptionClaim> claims, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var references = claims.Select(c => c.ExceptionId).Distinct(StringComparer.Ordinal).ToList();
        var records = await db.ControlExceptions.AsNoTracking().Where(e => references.Contains(e.Reference)).ToDictionaryAsync(e => e.Reference, cancellationToken);
        return claims
            .Where(c => records.TryGetValue(c.ExceptionId, out var record)
                        && record.Covers(c.Component, c.ControlId, c.Target?.Kind, c.Target?.Name, c.Expires, now))
            .ToHashSet();
    }
}

/// <summary>
/// The registry's own exception verifier: its controls file's exceptions are confirmed against its database.
/// </summary>
/// <param name="scopes">Scope factory (the database context is scoped).</param>
/// <param name="clock">Clock.</param>
public sealed class RegistryExceptionVerifier(IServiceScopeFactory scopes, TimeProvider clock) : IControlExceptionVerifier
{
    /// <inheritdoc />
    public async Task<IReadOnlySet<ExceptionClaim>> ConfirmAsync(IReadOnlyList<ExceptionClaim> claims, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ControlExceptionConfirmation.ConfirmAsync(scope.ServiceProvider.GetRequiredService<RegistryDbContext>(), claims, clock.GetUtcNow(), cancellationToken);
    }
}
