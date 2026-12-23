using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Platform.Policy;

namespace Agent.Sdk.Testing;

/// <summary>
/// The registry as an agent sees it: its own handoff routes and risk tier from its approved contract
/// (<c>GET /v1/self/handoff</c>). Add routes as a contract would declare them; take it down to test the agent's
/// refusal to run without them.
/// </summary>
public sealed class FakeAgentRegistry : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, PolicyHandoffRouteDto> _routes = new(StringComparer.Ordinal);

    /// <summary>The agent's risk tier.</summary>
    public int? RiskTier { get; set; } = 2;

    /// <summary>When set, the registry is unreachable.</summary>
    public bool Down { get; set; }

    /// <summary>Bearer tokens presented.</summary>
    public ConcurrentQueue<string> Authorizations { get; } = new();

    /// <summary>
    /// Declares a route, as an approved contract would.
    /// </summary>
    /// <param name="persona">Persona.</param>
    /// <param name="role">Receiving role.</param>
    /// <param name="channel">Channel name.</param>
    /// <param name="ackMinutes">Acknowledgement SLA.</param>
    /// <param name="fallback"><c>hold</c> or <c>close</c>.</param>
    /// <param name="transcriptAllowed">Whether the transcript may be sent.</param>
    /// <param name="realTime">Whether the role is reachable in real time.</param>
    /// <returns>This registry.</returns>
    public FakeAgentRegistry Route(string persona, string role, string channel, int ackMinutes = 15, string fallback = "hold", bool transcriptAllowed = false, bool realTime = false)
    {
        _routes[persona] = new PolicyHandoffRouteDto(persona, role, channel, ackMinutes, fallback, transcriptAllowed, realTime);
        return this;
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Down) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        Authorizations.Enqueue(request.Headers.Authorization?.ToString() ?? string.Empty);
        if (request.RequestUri?.AbsolutePath != "/v1/self/handoff") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new AgentHandoffTermsDto("agent-under-test", RiskTier, [.. _routes.Values])),
        });
    }
}
