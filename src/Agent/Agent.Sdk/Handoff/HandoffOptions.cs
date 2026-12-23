namespace Agent.Sdk.Handoff;

/// <summary>
/// Why a task goes to a person (AR-F11). Every trigger is always on: an agent cannot opt out of any of them.
/// </summary>
public static class HandoffTriggers
{
    /// <summary>The user asked for a person.</summary>
    public const string UserRequest = "user_request";

    /// <summary>The guardrail withheld content, or regulated data was caught in a prompt or a tool result.</summary>
    public const string GuardrailBlock = "guardrail_block";

    /// <summary>The model said it is not confident enough to answer.</summary>
    public const string LowConfidence = "low_confidence";

    /// <summary>Tool calls failed repeatedly.</summary>
    public const string RepeatedToolFailure = "repeated_tool_failure";

    /// <summary>The answer fell in a high-risk output class (content safety, NFR-AITRUST-02).</summary>
    public const string HighRiskOutput = "high_risk_output";

    /// <summary>A loop bound stopped the turn (AR-F07).</summary>
    public const string BoundedStop = "bounded_stop";
}

/// <summary>
/// What happens when a handoff is not acknowledged within its SLA (AR-F14).
/// </summary>
public enum HandoffFallback
{
    /// <summary>The user is told a person will follow up, and the task waits.</summary>
    Hold,

    /// <summary>The task is closed safely and the user is given next steps.</summary>
    Close,
}

/// <summary>
/// Where handoff routes come from.
/// </summary>
public enum HandoffRouteSource
{
    /// <summary>The agent's approved contract in the registry (every environment but Development must use it).</summary>
    Registry,

    /// <summary>This configuration's <see cref="HandoffOptions.Routes"/> (Development only).</summary>
    Configuration,
}

/// <summary>
/// Handoff settings, bound from <c>Handoff</c> (AR-F12). The routes (receiving role, channel, SLA, fallback per persona)
/// are contract terms, read from the registry with the agent's own identity; this section holds only what belongs to
/// the deployment: where each channel is, and who may act on a handoff.
/// </summary>
public sealed class HandoffOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Handoff";

    /// <summary>Longest allowed acknowledgement SLA.</summary>
    public const int MaxAckMinutes = 24 * 60;

    /// <summary>Where routes come from.</summary>
    public HandoffRouteSource Source { get; set; } = HandoffRouteSource.Registry;

    /// <summary>The registry, when routes come from the contract.</summary>
    public RegistryEndpointOptions Registry { get; set; } = new();

    /// <summary>Routes for local development, when <see cref="Source"/> is <see cref="HandoffRouteSource.Configuration"/>.</summary>
    public List<HandoffRoute> Routes { get; set; } = [];

    /// <summary>Channels by name: where handoffs are delivered (a staff queue, a contact-centre transfer, a ticket system).</summary>
    public Dictionary<string, HandoffChannelOptions> Channels { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Personas whose members may acknowledge and return handoffs (staff, or a system persona for a channel). A staff
    /// persona is never served: startup refuses one that a configured route serves, and a contract route for one is
    /// ignored. A staff caller also needs the handoff's receiving role among their token's scopes or roles.
    /// </summary>
    public List<string> StaffPersonas { get; set; } = [];

    /// <summary>What the user is told when the agent hands over.</summary>
    public string HandedOffNotice { get; set; } = "A member of our team will continue this conversation with you shortly.";

    /// <summary>What the user is told when the SLA passes and the task waits.</summary>
    public string HoldNotice { get; set; } = "Thank you for waiting. Your request is in our team's queue and someone will contact you.";

    /// <summary>What the user is told when the SLA passes and the task is closed.</summary>
    public string ClosureNotice { get; set; } = "We could not connect you with our team right now. Please contact us through your usual service channel, quoting reference {0}.";

    /// <summary>How often overdue handoffs are checked.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long routes read from the registry are reused before they are read again.</summary>
    public TimeSpan RoutesCacheFor { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Checks the settings. An agent that could drop a user silently does not start.
    /// </summary>
    /// <param name="isDevelopment">Whether configured routes and plain-HTTP channels are allowed.</param>
    /// <exception cref="InvalidOperationException">When a setting is missing or invalid.</exception>
    public void Validate(bool isDevelopment)
    {
        if (StaffPersonas.Count == 0) throw Invalid("StaffPersonas must name who may acknowledge and return handoffs");
        if (Channels.Count == 0) throw Invalid("at least one channel is required");
        foreach (var (name, channel) in Channels)
        {
            if (channel.Endpoint is not { IsAbsoluteUri: true }) throw Invalid($"channel '{name}' needs an absolute Endpoint");
            if (channel.Endpoint.Scheme != Uri.UriSchemeHttps && !isDevelopment) throw Invalid($"channel '{name}' must use HTTPS");
        }

        if (Source == HandoffRouteSource.Registry)
        {
            if (Registry.Endpoint is not { IsAbsoluteUri: true } || string.IsNullOrWhiteSpace(Registry.Scope)) throw Invalid("Registry:Endpoint and Registry:Scope are required to read the contract's routes");
            if (Registry.Endpoint.Scheme != Uri.UriSchemeHttps && !isDevelopment) throw Invalid("Registry:Endpoint must use HTTPS");
            return;
        }

        if (!isDevelopment) throw Invalid("routes come from the contract (Source: Registry) outside Development");
        if (Routes.Count == 0) throw Invalid("at least one route is required");
        foreach (var duplicate in Routes.GroupBy(r => r.Persona).Where(g => g.Count() > 1)) throw Invalid($"persona '{duplicate.Key}' has more than one route");
        foreach (var route in Routes)
        {
            if (string.IsNullOrWhiteSpace(route.Persona) || string.IsNullOrWhiteSpace(route.Role)) throw Invalid("every route needs a persona and a receiving role");
            if (IsStaff(route.Persona)) throw Invalid($"persona '{route.Persona}' is both served and a staff persona; staff need a persona of their own");
            if (!Channels.ContainsKey(route.Channel)) throw Invalid($"route for '{route.Persona}' names unknown channel '{route.Channel}'");
            if (route.AckMinutes is < 1 or > MaxAckMinutes) throw Invalid($"route for '{route.Persona}' needs AckMinutes between 1 and {MaxAckMinutes}");
        }
    }

    /// <summary>
    /// Returns whether a persona may act on handoffs. A staff persona is never served, so no one acts on a handoff as
    /// the persona it was raised for.
    /// </summary>
    /// <param name="persona">Persona.</param>
    /// <returns><c>true</c> for a staff persona.</returns>
    public bool IsStaff(string persona) => StaffPersonas.Contains(persona, StringComparer.Ordinal);

    /// <summary>
    /// Creates a configuration error.
    /// </summary>
    private static InvalidOperationException Invalid(string problem) => new($"{SectionName}: {problem}.");
}

/// <summary>
/// The registry, as the agent reads its own terms there.
/// </summary>
public sealed class RegistryEndpointOptions
{
    /// <summary>Registry base URL (HTTPS).</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>Scope of the agent's token for the registry (the agent holds the <c>Registry.Agent</c> role).</summary>
    public string Scope { get; set; } = string.Empty;
}

/// <summary>
/// Where one persona's handoffs go.
/// </summary>
public sealed class HandoffRoute
{
    /// <summary>Persona.</summary>
    public string Persona { get; set; } = string.Empty;

    /// <summary>Receiving role (e.g. <c>pharmacy-support</c>).</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Channel name (<see cref="HandoffOptions.Channels"/>).</summary>
    public string Channel { get; set; } = string.Empty;

    /// <summary>Minutes within which a person or system must acknowledge.</summary>
    public int AckMinutes { get; set; } = 15;

    /// <summary>What happens when no one acknowledges in time.</summary>
    public HandoffFallback Fallback { get; set; } = HandoffFallback.Hold;

    /// <summary>Whether the raw transcript may be sent; otherwise the summary is redacted (AR-F13).</summary>
    public bool TranscriptAllowed { get; set; }

    /// <summary>Whether the role is a person reachable in real time (required from risk tier 3, AR-F12).</summary>
    public bool RealTime { get; set; }
}

/// <summary>
/// One delivery channel: an HTTP endpoint that creates the human-side work item, called with the agent's workload
/// token. A queue, contact-centre or ticketing product sits behind a small adapter with this contract.
/// </summary>
public sealed class HandoffChannelOptions
{
    /// <summary>Endpoint receiving <c>POST</c> of the handoff payload.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>Scope of the agent's token for the channel.</summary>
    public string Scope { get; set; } = string.Empty;
}
