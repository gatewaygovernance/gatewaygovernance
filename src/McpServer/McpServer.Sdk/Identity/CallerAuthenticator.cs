using System.Text.Json;
using McpServer.Sdk.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Identity.Providers.Scopes;
using Platform.Policy;

namespace McpServer.Sdk.Identity;

/// <summary>
/// The caller of one request: the agent and the person it acts for (dual token, HI-02).
/// </summary>
/// <param name="AgentPrincipal">Validated agent principal.</param>
/// <param name="AgentProvider">Identity provider that vouched for the agent (the gateway under token exchange).</param>
/// <param name="Subject">Validated person.</param>
/// <param name="Scopes">Scopes of the token in <c>Authorization</c> (the agent's delegated scopes).</param>
public sealed record McpCaller(string AgentPrincipal, string AgentProvider, ValidatedIdentity Subject, IReadOnlySet<string> Scopes)
{
    /// <summary>The person's persona.</summary>
    public string Persona => Subject.Persona!;
}

/// <summary>
/// Authenticates a request (MS-01, MS-02): the gateway channel first, then the tokens the forwarding strategy delivers,
/// validated against the trusted issuer set (HI-04) and bound to this server's audience. Any doubt is a refusal.
/// </summary>
/// <param name="options">Connector options.</param>
/// <param name="channel">Gateway channel check.</param>
/// <param name="providers">Trusted identity providers.</param>
public sealed class CallerAuthenticator(IOptions<ConnectorOptions> options, GatewayChannel channel, IdentityProviderRegistry providers)
{
    /// <summary>Provider id recorded for an agent the gateway vouched for under token exchange.</summary>
    public const string GatewayVouched = "gateway";

    private readonly ConnectorOptions _options = options.Value;

    /// <summary>
    /// Authenticates the caller.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <returns>The caller.</returns>
    /// <exception cref="McpServerDenial">When the channel, a token or the persona is missing or invalid.</exception>
    public async Task<McpCaller> AuthenticateAsync(HttpContext http)
    {
        channel.Verify(http);
        var bearer = Bearer(http);
        var exchange = _options.Forwarding == CredentialForwardingNames.TokenExchange;
        McpCaller caller;
        if (exchange)
        {
            if (bearer is null) throw McpServerDenial.Unauthorized(McpServerReasons.SubjectTokenMissing, "A token for the person is required in Authorization.");
            var principal = http.Request.Headers[_options.ActorHeader].ToString();
            if (string.IsNullOrWhiteSpace(principal)) throw McpServerDenial.Unauthorized(McpServerReasons.ActorTokenMissing, $"The agent principal is required in {_options.ActorHeader}.");
            var subject = await ValidateAsync(bearer, TokenRole.Subject, http.RequestAborted);
            RequireAudience(subject);
            RequireActor(subject, principal);
            caller = new McpCaller(principal, GatewayVouched, subject, Scopes(subject));
        }
        else
        {
            if (bearer is null) throw McpServerDenial.Unauthorized(McpServerReasons.ActorTokenMissing, "The agent token is required in Authorization.");
            var subjectToken = http.Request.Headers[_options.SubjectTokenHeader].ToString();
            if (string.IsNullOrWhiteSpace(subjectToken)) throw McpServerDenial.Unauthorized(McpServerReasons.SubjectTokenMissing, $"The person's token is required in {_options.SubjectTokenHeader}.");
            var actor = await ValidateAsync(bearer, TokenRole.Actor, http.RequestAborted);
            var subject = await ValidateAsync(subjectToken, TokenRole.Subject, http.RequestAborted);
            caller = new McpCaller(actor.Subject, actor.ProviderId, subject, Scopes(actor));
        }

        if (string.IsNullOrWhiteSpace(caller.Subject.Persona)) throw McpServerDenial.Forbidden(McpServerReasons.PersonaMissing, "The person's token carries no persona.");
        return caller;
    }

    /// <summary>
    /// Reads the bearer token, if any.
    /// </summary>
    private static string? Bearer(HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && header.Length > 7 ? header[7..].Trim() : null;
    }

    /// <summary>
    /// Validates a token in a role, converting rejections.
    /// </summary>
    private async Task<ValidatedIdentity> ValidateAsync(string token, TokenRole role, CancellationToken cancellationToken)
    {
        try
        {
            return await providers.ValidateAsync(token, new TokenValidationContext(role, null), cancellationToken);
        }
        catch (IdentityRejection rejection)
        {
            throw McpServerDenial.From(rejection);
        }
    }

    /// <summary>
    /// Requires the token to name this server's audience (MS-01). Providers also check audiences; this holds even when a
    /// provider's configuration lists more than one.
    /// </summary>
    private void RequireAudience(ValidatedIdentity identity)
    {
        var audiences = identity.Claims.GetValueOrDefault("aud") switch
        {
            string single => [single],
            string[] many => many,
            _ => Array.Empty<string>(),
        };
        if (!audiences.Contains(_options.Audience, StringComparer.Ordinal))
        {
            throw McpServerDenial.Unauthorized(McpServerReasons.AudienceMismatch, "The token was not issued for this server.");
        }
    }

    /// <summary>
    /// Under token exchange, binds the agent principal header to the exchanged token: when the token names its actor
    /// (<c>act.sub</c>, RFC 8693, or else <c>azp</c>), the header must name the same principal, so a token exchanged for
    /// one agent cannot be presented as another's.
    /// </summary>
    private static void RequireActor(ValidatedIdentity subject, string principal)
    {
        if (ActorOf(subject) is { } actor && !string.Equals(actor, principal, StringComparison.Ordinal))
        {
            throw McpServerDenial.Unauthorized(McpServerReasons.TokenInvalid, "The token was exchanged for another agent.");
        }
    }

    /// <summary>
    /// Reads the actor a token was exchanged for: <c>act.sub</c> (a JSON object claim), else <c>azp</c>.
    /// </summary>
    private static string? ActorOf(ValidatedIdentity identity)
    {
        if (!identity.Claims.TryGetValue("act", out var act)) return identity.Claims.GetValueOrDefault("azp") as string;
        return (act is string single ? ActSubject(single) : null) ?? throw McpServerDenial.Unauthorized(McpServerReasons.TokenInvalid, "The token's act claim does not name an actor.");
    }

    /// <summary>
    /// Reads <c>sub</c> of an <c>act</c> claim, or <c>null</c> when it is not an object naming one.
    /// </summary>
    private static string? ActSubject(string act)
    {
        try
        {
            using var document = JsonDocument.Parse(act);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("sub", out var sub) && sub.ValueKind == JsonValueKind.String ? sub.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a token's scopes.
    /// </summary>
    private static IReadOnlySet<string> Scopes(ValidatedIdentity identity) =>
        identity.Scopes ?? TokenScopes.Read(identity.Claims, IdentityProviderOptions.DefaultScopeClaims);
}
