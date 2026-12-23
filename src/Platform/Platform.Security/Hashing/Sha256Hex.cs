using System.Security.Cryptography;
using System.Text;

namespace Platform.Security.Hashing;

/// <summary>
/// Lower-case hex SHA-256 helpers used for content hashes, cache keys and ETags across services.
/// </summary>
public static class Sha256Hex
{
    /// <summary>
    /// Hashes UTF-8 text.
    /// </summary>
    /// <param name="text">Text to hash.</param>
    /// <returns>64-character lower-case hex digest.</returns>
    public static string Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Hashes several parts joined by an ASCII unit separator, so different part boundaries never collide.
    /// </summary>
    /// <param name="parts">Parts to hash (null treated as empty).</param>
    /// <returns>64-character lower-case hex digest.</returns>
    public static string OfParts(params string?[] parts) => Of(string.Join('\u001F', parts.Select(p => p ?? string.Empty)));
}
