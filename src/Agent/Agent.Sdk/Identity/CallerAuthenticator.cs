using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Platform.Identity;
using Platform.Identity.Providers;

namespace Agent.Sdk.Identity;

/// <summary>
/// The person a turn is for: their validated identity and their token exactly as presented, which the agent forwards to
/// both gateways unchanged (HI-02 dual-token propagation).
/// </summary>
/// <param name="Subject">Validated person.</param>
/// <param name="Token">The person's token.</param>
public sealed record AgentCaller(ValidatedIdentity Subject, string Token)
{
    /// <summary>The person's persona.</summary>
    public string Persona => Subject.Persona!;

    /// <summary>A stable key for the person's state: provider and principal.</summary>
    public string SubjectKey => $"{Subject.ProviderId}:{Subject.Subject}";
}

/// <summary>
/// Raised when a caller of the agent's API is not acceptable.
/// </summary>
/// <param name="status">HTTP status (401 or 403, 503 when the issuer is unreachable).</param>
/// <param name="reason">Machine-readable reason.</param>
/// <param name="message">Message.</param>
public sealed class CallerRejectedException(int status, string reason, string message) : Exception(message)
{
    /// <summary>HTTP status.</summary>
    public int Status { get; } = status;

    /// <summary>Machine-readable reason.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Validates the person's token on each call to the agent's API: a trusted issuer for people (HI-04), this agent's
/// audience, and a persona. Anything else is refused before any agent code runs.
/// </summary>
/// <param name="options">Agent options.</param>
/// <param name="providers">Trusted identity providers.</param>
public sealed class CallerAuthenticator(IOptions<AgentOptions> options, IdentityProviderRegistry providers)
{
    /// <summary>
    /// Authenticates a request.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <returns>The caller.</returns>
    /// <exception cref="CallerRejectedException">When the token is missing, invalid, for another audience, or carries no persona.</exception>
    public async Task<AgentCaller> AuthenticateAsync(HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length <= 7)
        {
            throw new CallerRejectedException(401, "subject_token_missing", "The person's token is required in Authorization.");
        }

        var token = header[7..].Trim();
        ValidatedIdentity subject;
        try
        {
            subject = await providers.ValidateAsync(token, new TokenValidationContext(TokenRole.Subject, null), http.RequestAborted);
        }
        catch (IdentityRejection rejection)
        {
            throw new CallerRejectedException(rejection.HttpStatus, rejection.Reason, rejection.Message);
        }

        var audiences = subject.Claims.GetValueOrDefault("aud") switch
        {
            string single => [single],
            string[] many => many,
            _ => Array.Empty<string>(),
        };
        if (!audiences.Contains(options.Value.Audience, StringComparer.Ordinal)) throw new CallerRejectedException(401, "audience_mismatch", "The token was not issued for this agent.");
        if (string.IsNullOrWhiteSpace(subject.Persona)) throw new CallerRejectedException(403, "persona_missing", "The person's token carries no persona.");
        return new AgentCaller(subject, token);
    }
}
