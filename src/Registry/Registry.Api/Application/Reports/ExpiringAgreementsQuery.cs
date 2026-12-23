using Microsoft.EntityFrameworkCore;
using Registry.Contracts.Reports;
using Registry.Domain.Common;
using Registry.Domain.Vendors;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Reports;

/// <summary>
/// Lists active vendor agreements that expire soon, so sponsors renew them before the agents that depend on them
/// fail their activation guards.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="clock">Time source.</param>
public sealed class ExpiringAgreementsQuery(RegistryDbContext db, TimeProvider clock)
{
    /// <summary>Largest look-ahead window accepted.</summary>
    public const int MaxWindowDays = 365;

    /// <summary>
    /// Returns active agreements expiring between today and <paramref name="withinDays"/> days from now, soonest first.
    /// </summary>
    /// <param name="withinDays">Look-ahead window in days (1-365).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Expiring agreements.</returns>
    public async Task<IReadOnlyList<ExpiringAgreementDto>> ListAsync(int withinDays, CancellationToken cancellationToken)
    {
        Guard.InRange(withinDays, 1, MaxWindowDays, "withinDays");
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var horizon = today.AddDays(withinDays);

        var vendors = await db.Vendors.AsNoTracking().ToListAsync(cancellationToken);
        return vendors
            .SelectMany(v => v.Agreements
                .Where(a => a.Status == AgreementStatus.Active && a.ExpiryDate is { } expiry && expiry >= today && expiry <= horizon)
                .Select(a => new ExpiringAgreementDto(v.Id, v.Name, a.AgreementType, a.ExpiryDate!.Value, a.ExpiryDate.Value.DayNumber - today.DayNumber)))
            .OrderBy(a => a.ExpiryDate)
            .ToList();
    }
}
