using System.Text;
using Azure.Core;

namespace Platform.UnitTests.Connections;

/// <summary>
/// A credential that returns an unsigned JWT for a fixed object id and records the scopes asked for.
/// </summary>
public sealed class FakeCredential : TokenCredential
{
    /// <summary>Object id in the token.</summary>
    public const string ObjectId = "11111111-2222-3333-4444-555555555555";

    /// <summary>Scopes requested so far.</summary>
    public List<string> Scopes { get; } = [];

    /// <summary>The token returned.</summary>
    public string Token { get; } = Jwt();

    /// <inheritdoc />
    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        lock (Scopes) Scopes.AddRange(requestContext.Scopes);
        return new AccessToken(Token, DateTimeOffset.UtcNow.AddHours(1));
    }

    /// <inheritdoc />
    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(GetToken(requestContext, cancellationToken));

    private static string Jwt()
    {
        static string Encode(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expires = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        return $"{Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{Encode($"{{\"oid\":\"{ObjectId}\",\"tid\":\"t\",\"exp\":{expires}}}")}.";
    }
}
