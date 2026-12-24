using System.Globalization;
using Platform.Policy;

namespace Platform.Identity.Sessions;

/// <summary>
/// The tier session limit (session-limit, ADR-0012 decision 6): an agent of a limited tier may act for a person only within
/// that many minutes of the person's authentication (<c>auth_time</c>, else the token's <c>iat</c>), and an MCP session
/// may last no longer. A subject token without either time cannot show its age and is treated as past the limit.
/// </summary>
public static class SessionLimit
{
    /// <summary>OIDC claim holding when the person authenticated.</summary>
    public const string AuthTimeClaim = "auth_time";

    /// <summary>JWT claim holding when the token was issued.</summary>
    public const string IssuedAtClaim = "iat";

    /// <summary>
    /// Returns why the call is past the agent's session limit.
    /// </summary>
    /// <param name="policy">The agent's effective policy.</param>
    /// <param name="subject">Validated subject token, if any.</param>
    /// <param name="sessionCreatedAt">When the MCP session began, for a stateful session.</param>
    /// <param name="now">Current time.</param>
    /// <returns>A message, or <c>null</c> when within the limit or the tier sets none.</returns>
    public static string? Exceeded(EffectivePolicyDto policy, ValidatedIdentity? subject, DateTimeOffset? sessionCreatedAt, DateTimeOffset now)
    {
        if (policy.TierRequirements?.MaxSessionMinutes is not { } minutes) return null;
        var limit = TimeSpan.FromMinutes(minutes);

        if (sessionCreatedAt is { } created && now - created > limit) return $"The session is older than the {minutes}-minute limit for this agent; re-initialize.";
        if (subject is null) return null;

        return AuthenticatedAt(subject) is { } authenticated && now - authenticated <= limit
            ? null
            : $"The person authenticated more than {minutes} minutes ago, the limit for this agent; re-authenticate.";
    }

    /// <summary>
    /// Returns when the person behind a token authenticated.
    /// </summary>
    /// <param name="subject">Validated token.</param>
    /// <returns><c>auth_time</c>, else <c>iat</c>, or <c>null</c> when the token carries neither.</returns>
    public static DateTimeOffset? AuthenticatedAt(ValidatedIdentity subject) => Seconds(subject, AuthTimeClaim) ?? Seconds(subject, IssuedAtClaim);

    /// <summary>
    /// Reads a Unix-seconds claim.
    /// </summary>
    private static DateTimeOffset? Seconds(ValidatedIdentity identity, string claim) =>
        identity.Claims.GetValueOrDefault(claim) is string text && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
}
