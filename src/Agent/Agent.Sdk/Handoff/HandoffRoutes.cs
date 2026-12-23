using System.Net;
using System.Net.Http.Json;
using Agent.Sdk.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Policy;

namespace Agent.Sdk.Handoff;

/// <summary>
/// Raised when the routes cannot be read and no unexpired copy exists: the agent does not run a turn it might not be
/// able to hand to a person.
/// </summary>
/// <param name="message">Message.</param>
/// <param name="inner">Underlying failure.</param>
public sealed class HandoffRoutesUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Resolves a persona's handoff route.
/// </summary>
public interface IHandoffRoutes
{
    /// <summary>
    /// Returns the route of a persona.
    /// </summary>
    /// <param name="persona">Persona.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The route, or <c>null</c> when the persona has none the agent may use.</returns>
    /// <exception cref="HandoffRoutesUnavailableException">When the routes cannot be read.</exception>
    Task<HandoffRoute?> ForAsync(string persona, CancellationToken cancellationToken);
}

/// <summary>
/// Routes from the agent's approved contract (ADR-0021): read from <c>GET /v1/self/handoff</c> with the agent's own
/// token and reused briefly. From risk tier 3, a route whose role is not reachable in real time is not usable
/// (AR-F12), so its persona is not served. No contract, or no route, means no service: the agent never runs a task it
/// could not hand to a person.
/// </summary>
/// <param name="options">Handoff settings.</param>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="credential">The agent's credential.</param>
/// <param name="clock">Time source.</param>
/// <param name="logger">Logger.</param>
public sealed class RegistryHandoffRoutes(
    IOptions<HandoffOptions> options, IHttpClientFactory httpClients, IAgentCredential credential, TimeProvider clock, ILogger<RegistryHandoffRoutes> logger) : IHandoffRoutes
{
    /// <summary>Named HTTP client for the registry.</summary>
    public const string ClientName = "agent-registry";

    /// <summary>Risk tier from which every route must reach a person in real time.</summary>
    public const int RealTimeTier = 3;

    private readonly SemaphoreSlim _refresh = new(1, 1);
    private (IReadOnlyDictionary<string, HandoffRoute> Routes, DateTimeOffset Expiry)? _cached;

    /// <inheritdoc />
    public async Task<HandoffRoute?> ForAsync(string persona, CancellationToken cancellationToken)
    {
        var routes = await RoutesAsync(cancellationToken);
        return routes.GetValueOrDefault(persona);
    }

    /// <summary>
    /// Returns the cached routes, reading them again once they expire.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, HandoffRoute>> RoutesAsync(CancellationToken cancellationToken)
    {
        if (_cached is { } fresh && fresh.Expiry > clock.GetUtcNow()) return fresh.Routes;
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            if (_cached is { } again && again.Expiry > clock.GetUtcNow()) return again.Routes;
            var routes = await FetchAsync(cancellationToken);
            _cached = (routes, clock.GetUtcNow() + options.Value.RoutesCacheFor);
            return routes;
        }
        finally
        {
            _refresh.Release();
        }
    }

    /// <summary>
    /// Reads the agent's terms from the registry.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, HandoffRoute>> FetchAsync(CancellationToken cancellationToken)
    {
        var registry = options.Value.Registry;
        AgentHandoffTermsDto? terms;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(registry.Endpoint!.AbsoluteUri.TrimEnd('/') + "/"), "v1/self/handoff"));
            request.Headers.Authorization = new("Bearer", await credential.GetTokenAsync(registry.Scope, cancellationToken));
            using var response = await httpClients.CreateClient(ClientName).SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return new Dictionary<string, HandoffRoute>();
            if (!response.IsSuccessStatusCode) throw new HandoffRoutesUnavailableException($"The registry answered {(int)response.StatusCode} for the agent's handoff routes.");
            terms = await response.Content.ReadFromJsonAsync<AgentHandoffTermsDto>(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or AgentIdentityUnavailableException or TaskCanceledException)
        {
            throw new HandoffRoutesUnavailableException("The agent's handoff routes could not be read from the registry.", ex);
        }

        var realTimeRequired = terms?.RiskTier >= RealTimeTier;
        var usable = new Dictionary<string, HandoffRoute>(StringComparer.Ordinal);
        foreach (var route in terms?.Routes ?? [])
        {
            if (realTimeRequired && !route.RealTime)
            {
                logger.LogWarning("The handoff route for persona {Persona} is not real time, which risk tier {Tier} requires; the persona is not served.", route.Persona, terms!.RiskTier);
                continue;
            }

            if (options.Value.IsStaff(route.Persona))
            {
                logger.LogError("The contract routes staff persona {Persona}; a staff persona is never served, so the route is ignored.", route.Persona);
                continue;
            }

            usable[route.Persona] = new HandoffRoute
            {
                Persona = route.Persona,
                Role = route.Role,
                Channel = route.Channel,
                AckMinutes = route.AckMinutes,
                Fallback = route.Fallback == "close" ? HandoffFallback.Close : HandoffFallback.Hold,
                TranscriptAllowed = route.TranscriptAllowed,
                RealTime = route.RealTime,
            };
        }

        return usable;
    }
}

/// <summary>
/// Routes from configuration, for local development only (startup refuses this source anywhere else).
/// </summary>
/// <param name="options">Handoff settings.</param>
public sealed class ConfiguredHandoffRoutes(IOptions<HandoffOptions> options) : IHandoffRoutes
{
    /// <inheritdoc />
    public Task<HandoffRoute?> ForAsync(string persona, CancellationToken cancellationToken) =>
        Task.FromResult(options.Value.Routes.FirstOrDefault(r => r.Persona == persona));
}
