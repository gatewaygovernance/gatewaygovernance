using System.Security.Claims;

namespace Registry.Api.Security;

/// <summary>
/// Resolves the stable caller identity used for audit records and separation-of-duties checks.
/// </summary>
public static class ClaimsPrincipalExtensions
{
    /// <summary>
    /// Returns the caller's immutable identifier: Entra <c>oid</c> when present, otherwise the token <c>sub</c>.
    /// Display names are never used because they can change and could defeat separation-of-duties checks.
    /// </summary>
    /// <param name="user">Authenticated principal.</param>
    /// <returns>The actor id, or <c>null</c> when the principal carries neither claim.</returns>
    public static string? ActorId(this ClaimsPrincipal user) =>
        user.FindFirst("oid")?.Value ?? user.FindFirst("sub")?.Value;

    /// <summary>
    /// Returns the caller's actor id, failing when an authenticated endpoint receives a token without one.
    /// </summary>
    /// <param name="user">Authenticated principal.</param>
    /// <returns>The actor id.</returns>
    /// <exception cref="InvalidOperationException">When the token has neither <c>oid</c> nor <c>sub</c>.</exception>
    public static string RequiredActorId(this ClaimsPrincipal user) =>
        user.ActorId() ?? throw new InvalidOperationException("The access token has no 'oid' or 'sub' claim.");
}
