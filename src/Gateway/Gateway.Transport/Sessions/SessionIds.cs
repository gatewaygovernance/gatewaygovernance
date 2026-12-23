using System.Security.Cryptography;
using Platform.Security.Hashing;

namespace Gateway.Transport.Sessions;

/// <summary>
/// Generates unguessable session ids and the hashes under which sessions are stored. Storing only the hash means a
/// leaked session store cannot be used to hijack sessions.
/// </summary>
public static class SessionIds
{
    /// <summary>
    /// Creates a new 256-bit session id (base64url, visible ASCII as the MCP spec requires).
    /// </summary>
    /// <returns>The session id.</returns>
    public static string Create() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Hashes a session id for storage and lookup.
    /// </summary>
    /// <param name="sessionId">Raw session id.</param>
    /// <returns>Hex SHA-256.</returns>
    public static string Hash(string sessionId) => Sha256Hex.Of(sessionId);
}
