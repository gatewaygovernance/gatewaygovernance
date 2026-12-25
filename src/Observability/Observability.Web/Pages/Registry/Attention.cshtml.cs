using Microsoft.AspNetCore.Mvc;
using Observability.Web.Api;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.BreakGlass;
using Registry.Contracts.Controls;
using Registry.Contracts.Reports;

namespace Observability.Web.Pages.Registry;

/// <summary>
/// One line of the attention page.
/// </summary>
/// <param name="What">Kind of item.</param>
/// <param name="Subject">Who or what it concerns.</param>
/// <param name="AgentId">The agent it concerns, if any.</param>
/// <param name="Detail">What is asked or ending.</param>
/// <param name="When">Since when it waits, or when it expires.</param>
public sealed record AttentionItem(string What, string Subject, Guid? AgentId, string Detail, DateTimeOffset When);

/// <summary>
/// What someone has to act on: decisions that wait, approvals and agreements about to expire, and incomplete agents.
/// </summary>
/// <param name="registry">The registry.</param>
/// <param name="clock">Clock.</param>
public sealed class AttentionModel(RegistryClient registry, TimeProvider clock) : RegistryPage(registry, clock)
{
    /// <summary>Items that wait for a decision, longest wait first.</summary>
    public IReadOnlyList<AttentionItem> Decisions { get; private set; } = [];

    /// <summary>Items that expire soon or have expired, soonest first.</summary>
    public IReadOnlyList<AttentionItem> Expiring { get; private set; } = [];

    /// <summary>Agents that miss something their state or their next state needs.</summary>
    public IReadOnlyList<AgentReadinessDto> Incomplete { get; private set; } = [];

    /// <summary>
    /// Gathers the items.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var contracts = Registry.PendingContractsAsync(cancellationToken);
        var reviews = Registry.BreakGlassToReviewAsync(cancellationToken);
        var exceptionList = Registry.ExceptionsAsync(cancellationToken);
        var agreements = Registry.ExpiringAgreementsAsync(RegistryFormat.SoonDays, cancellationToken);
        var recertifications = Registry.RecertificationsDueAsync(RegistryFormat.SoonDays, cancellationToken);
        var completeness = Registry.CompletenessAsync(cancellationToken);
        var agents = await Registry.AgentsAsync(cancellationToken);
        if (!agents.Ok) return Failed(agents);

        var names = agents.Value!.ToDictionary(a => a.Id, a => a.Name);
        var exceptions = await OrProblem(exceptionList) ?? [];
        Decisions =
        [
            .. (await OrProblem(contracts) ?? []).Select(c => Contract(c, names))
                .Concat((await OrProblem(reviews) ?? []).Select(b => BreakGlass(b, names)))
                .Concat(exceptions.Where(x => x.Status == "Requested").Select(x => Exception(x, x.RequestedAt)))
                .OrderBy(i => i.When),
        ];
        var today = Now.UtcDateTime.Date;
        Expiring =
        [
            .. (await OrProblem(recertifications) ?? []).Select(r => new AttentionItem(
                    "Agent approval", r.Name, r.AgentId, r.LastRecertifiedAt is { } last ? $"Last recertified {RegistryFormat.Date(last)}" : "Never recertified",
                    RegistryFormat.NextReview(r.DueAt, r.ExpiresAt) ?? Now))
                .Concat((await OrProblem(agreements) ?? []).Select(a => new AttentionItem("Vendor agreement", a.VendorName, null, a.AgreementType, Start(a.ExpiryDate))))
                .Concat(exceptions
                    .Where(x => x.Status == "Approved" && Start(x.ExpiresOn) >= today && Start(x.ExpiresOn) <= today.AddDays(RegistryFormat.SoonDays))
                    .Select(x => Exception(x, Start(x.ExpiresOn))))
                .OrderBy(i => i.When),
        ];
        Incomplete = (await OrProblem(completeness))?.Agents ?? [];
        return Page();
    }

    private static AttentionItem Contract(AccessContractResponse contract, Dictionary<Guid, string> names) => new(
        contract.Status == ContractStatus.PendingReview ? "Contract review" : "Contract approval",
        names.GetValueOrDefault(contract.AgentId, RegistryFormat.None), contract.AgentId, $"Version {contract.Version}, {RegistryFormat.Count(contract.Grants.Count, "grant")}", contract.UpdatedAt);

    private static AttentionItem BreakGlass(BreakGlassResponse grant, Dictionary<Guid, string> names) =>
        new("Emergency access review", names.GetValueOrDefault(grant.AgentId, RegistryFormat.None), grant.AgentId, grant.Reason, grant.RequestedAt);

    private static AttentionItem Exception(ControlExceptionResponse exception, DateTimeOffset when) =>
        new("Control exception", exception.TargetName ?? exception.Component, null, $"{exception.Reference}, {exception.ControlId}: {exception.Reason}", when);

    private static DateTimeOffset Start(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
