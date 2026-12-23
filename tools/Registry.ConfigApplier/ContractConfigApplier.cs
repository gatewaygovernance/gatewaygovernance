using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;

namespace Registry.ConfigApplier;

/// <summary>
/// Applies <c>config/contracts</c>: when a file's terms differ from the agent's latest live version, a new draft is
/// created and submitted for compliance review. Review and approval happen in the registry workflow, never here.
/// </summary>
/// <param name="client">Registry client.</param>
/// <param name="options">Applier options.</param>
internal sealed class ContractConfigApplier(RegistryClient client, ApplierOptions options)
{
    /// <summary>
    /// Submits a new contract version for every changed file.
    /// </summary>
    /// <param name="contracts">Parsed contract files.</param>
    /// <param name="log">Plan / result output.</param>
    /// <returns>A task completing when all files are processed.</returns>
    public async Task ApplyAsync(IReadOnlyList<(string Name, ContractDocument Document)> contracts, TextWriter log)
    {
        foreach (var (_, document) in contracts)
        {
            var terms = ToTerms(document);
            if (options.DryRun)
            {
                log.WriteLine($"[plan] contract for '{document.Agent}' with {terms.Grants.Count} grants");
                continue;
            }

            var agent = (await client.SendAsync<List<AgentResponse>>(HttpMethod.Get, $"/v1/agents?externalKey={Uri.EscapeDataString(document.Agent)}"))
                .SingleOrDefault() ?? throw new InvalidOperationException($"Agent '{document.Agent}' is not registered.");

            var versions = await client.SendAsync<List<AccessContractResponse>>(HttpMethod.Get, $"/v1/agents/{agent.Id}/contracts");
            var latest = versions.FirstOrDefault(v => v.Status is not (ContractStatus.Rejected or ContractStatus.Revoked));
            if (latest is not null && SameTerms(latest, terms))
            {
                log.WriteLine($"[unchanged] contract for '{document.Agent}' (v{latest.Version}, {latest.Status})");
                continue;
            }

            var draft = await client.SendAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/agents/{agent.Id}/contracts", terms);
            await client.SendAsync<AccessContractResponse>(HttpMethod.Post, $"/v1/contracts/{draft.Id}/submit");
            log.WriteLine($"[submitted] contract for '{document.Agent}' v{draft.Version} awaiting compliance review");
        }
    }

    /// <summary>
    /// Converts a contract document into a terms request.
    /// </summary>
    private static ContractTermsRequest ToTerms(ContractDocument document) => new(
        document.Grants.Select(g =>
        {
            var (kind, name) = g.Capability();
            return new ContractGrantDto(g.Persona, g.Server, name, g.DataClasses.Order(StringComparer.Ordinal).ToList(), g.CallsPerMinute, kind, g.CaptureContent);
        }).ToList(),
        DateTimeOffset.Parse(document.EffectiveFrom),
        string.IsNullOrWhiteSpace(document.ExpiresAt) ? null : DateTimeOffset.Parse(document.ExpiresAt),
        document.AgentCallsPerMinute,
        string.IsNullOrWhiteSpace(document.ShadowUntil) ? null : DateTimeOffset.Parse(document.ShadowUntil),
        document.Budgets.Select(b => new ContractBudgetDto(b.Persona, b.TokensPerDay, b.SpendPerMonth, b.Currency)).ToList(),
        document.Handoff.Select(h => new ContractHandoffRouteDto(h.Persona, h.Role, h.Channel, h.AckMinutes, h.Fallback, h.TranscriptAllowed, h.RealTime)).ToList());

    /// <summary>
    /// Compares a stored version with file terms (grants as a set, plus window, ceilings, shadow period, budgets and
    /// handoff routes).
    /// </summary>
    private static bool SameTerms(AccessContractResponse existing, ContractTermsRequest terms)
    {
        static string Key(ContractGrantDto g) => $"{g.Persona}|{g.ServerKey}|{g.Kind ?? "tool"}|{g.ToolName}|{string.Join(',', g.DataClasses)}|{g.CallsPerMinute}|{g.CaptureContent}";
        return existing.Grants.Select(Key).ToHashSet().SetEquals(terms.Grants.Select(Key))
               && existing.EffectiveFrom == terms.EffectiveFrom
               && existing.ExpiresAt == terms.ExpiresAt
               && existing.AgentCallsPerMinute == terms.AgentCallsPerMinute
               && existing.ShadowUntil == terms.ShadowUntil
               && (existing.Budgets ?? []).ToHashSet().SetEquals(terms.Budgets ?? [])
               && (existing.Handoff ?? []).ToHashSet().SetEquals(terms.Handoff ?? []);
    }
}
