using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Platform.Policy;
using Platform.Policy.Client.Auth;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.People;
using Registry.Contracts.Themes;

namespace Observability.Core.Directory;

/// <summary>
/// Reads agents, people and themes from the registry API as <c>Registry.Reader</c>, caching a snapshot for
/// <see cref="CacheFor"/>. Budgets come from each agent's in-force contract and are cached the same way.
/// </summary>
/// <param name="http">Client whose base address is the registry.</param>
/// <param name="tokens">The service's own registry token.</param>
/// <param name="clock">Time source.</param>
public sealed class RegistryAgentDirectory(HttpClient http, IRegistryTokenSource tokens, TimeProvider clock) : IAgentDirectory
{
    /// <summary>Named HTTP client.</summary>
    public const string ClientName = "registry-directory";

    /// <summary>How long a snapshot is used before it is read again.</summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly Dictionary<Guid, (decimal? Budget, string? Currency, DateTimeOffset At)> _budgets = [];
    private Snapshot? _snapshot;

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentProfile>> AgentsAsync(CancellationToken cancellationToken) =>
        (await SnapshotAsync(cancellationToken)).Agents.Values.ToList();

    /// <inheritdoc />
    public async Task<AgentProfile?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!(await SnapshotAsync(cancellationToken)).Agents.TryGetValue(id, out var agent)) return null;
        lock (_budgets)
        {
            if (_budgets.TryGetValue(id, out var cached) && clock.GetUtcNow() - cached.At < CacheFor) return agent with { MonthlyBudget = cached.Budget, Currency = cached.Currency };
        }

        var contracts = await GetAsync<List<AccessContractResponse>>($"v1/agents/{id}/contracts", cancellationToken) ?? [];
        var budget = contracts.FirstOrDefault(c => c.IsEnforceable)?.Budgets?.FirstOrDefault(b => b.Persona is null && b.SpendPerMonth is not null);
        lock (_budgets) _budgets[id] = (budget?.SpendPerMonth, budget?.Currency, clock.GetUtcNow());
        return agent with { MonthlyBudget = budget?.SpendPerMonth, Currency = budget?.Currency };
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<Guid>> PersonsAsync(string subject, CancellationToken cancellationToken) =>
        (await SnapshotAsync(cancellationToken)).PersonsBySubject.TryGetValue(subject, out var ids) ? ids : new HashSet<Guid>();

    /// <summary>
    /// The current snapshot, reading the registry when it is stale.
    /// </summary>
    private async Task<Snapshot> SnapshotAsync(CancellationToken cancellationToken)
    {
        if (_snapshot is { } current && clock.GetUtcNow() - current.At < CacheFor) return current;
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            if (_snapshot is { } fresh && clock.GetUtcNow() - fresh.At < CacheFor) return fresh;
            var agents = await GetAsync<List<AgentResponse>>("v1/agents", cancellationToken) ?? [];
            var people = await GetAsync<List<PersonResponse>>("v1/persons", cancellationToken) ?? [];
            var themes = (await GetAsync<List<ThemeResponse>>("v1/themes", cancellationToken) ?? []).ToDictionary(t => t.Id, t => t.Name);
            _snapshot = new Snapshot(
                agents.Where(a => a.LifecycleState != LifecycleState.Retired).ToDictionary(a => a.Id, a => Profile(a, themes)),
                people.Where(p => p.Active && p.IdentityProviderSubject is not null)
                    .GroupBy(p => p.IdentityProviderSubject!, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(p => p.Id).ToHashSet(), StringComparer.Ordinal),
                clock.GetUtcNow());
            return _snapshot;
        }
        finally
        {
            _refresh.Release();
        }
    }

    /// <summary>
    /// Maps a registry agent.
    /// </summary>
    private static AgentProfile Profile(AgentResponse agent, IReadOnlyDictionary<Guid, string> themes) => new(
        agent.Id,
        agent.ExternalKey,
        agent.Name,
        agent.SponsorId,
        agent.Environments.Select(e => e.SponsorOverrideId).OfType<Guid>().Distinct().ToList(),
        agent.RiskTier,
        agent.HandlesRegulatedData,
        agent.BusinessThemeId,
        themes.GetValueOrDefault(agent.BusinessThemeId),
        (agent.Escalation ?? []).Select(r => new PolicyEscalationRouteDto(r.Severity, r.Role, r.Channel, r.AckSlaMinutes)).ToList());

    /// <summary>
    /// Reads one registry resource with the service's token.
    /// </summary>
    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (await tokens.GetTokenAsync(cancellationToken) is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);
    }

    /// <summary>
    /// One read of the registry.
    /// </summary>
    private sealed record Snapshot(IReadOnlyDictionary<Guid, AgentProfile> Agents, IReadOnlyDictionary<string, IReadOnlySet<Guid>> PersonsBySubject, DateTimeOffset At);
}
