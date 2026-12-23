using System.Security.Claims;

namespace Platform.Security.Authentication;

/// <summary>
/// Authentication method references (<c>amr</c>, RFC 8176) that prove multi-factor authentication, shared by every
/// admin plane (gateway, registry) so admin-mfa is checked one way everywhere.
/// </summary>
public static class AuthenticationMethods
{
    /// <summary>Claim carrying the authentication methods.</summary>
    public const string Claim = "amr";

    /// <summary>Methods accepted as MFA unless configured otherwise.</summary>
    public static IReadOnlyList<string> DefaultMfaMethods { get; } = ["mfa", "otp", "hwk", "fido"];

    /// <summary>
    /// Returns whether the principal authenticated with one of the accepted MFA methods.
    /// </summary>
    /// <param name="user">Authenticated principal.</param>
    /// <param name="methods">Accepted <c>amr</c> values (case-insensitive).</param>
    /// <returns><c>true</c> when an accepted method is present.</returns>
    public static bool ProveMfa(ClaimsPrincipal user, IEnumerable<string> methods)
    {
        var accepted = methods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return user.FindAll(Claim).Any(c => accepted.Contains(c.Value));
    }
}
