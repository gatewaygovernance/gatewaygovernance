using System.Net;
using System.Security.Cryptography;
using Gateway.IntegrationTests.Infrastructure;
using Microsoft.IdentityModel.Tokens;

namespace Gateway.IntegrationTests;

/// <summary>
/// Dual-token validation (MG-I03, MG-03): both tokens required, each from an issuer trusted for its role, with strict
/// signature, audience, lifetime and algorithm checks.
/// </summary>
public sealed class IdentityTests : GatewayTestBase
{
    /// <summary>Missing agent token: 401 with the protected-resource metadata pointer.</summary>
    [Fact]
    public async Task MissingActorToken_Is401WithResourceMetadata()
    {
        var client = new McpTestClient(Gateway.CreateClient(), null, Gateway.HumanIssuer.Token("human"));

        var reply = await client.InitializeAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
        Assert.Equal("actor_token_missing", reply.Reason);
        Assert.Contains("resource_metadata=\"https://gateway.test/.well-known/oauth-protected-resource\"", reply.Headers.WwwAuthenticate.ToString());
    }

    /// <summary>Missing human token: 401.</summary>
    [Fact]
    public async Task MissingSubjectToken_Is401()
    {
        var reply = await new McpTestClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), null).InitializeAsync();

        Assert.Equal("subject_token_missing", reply.Reason);
    }

    /// <summary>A human-issuer token cannot be used as the agent token (role binding).</summary>
    [Fact]
    public async Task SubjectIssuerToken_AsActor_IsUntrusted()
    {
        var reply = await new McpTestClient(Gateway.CreateClient(), Gateway.HumanIssuer.Token(AgentPrincipal), Gateway.HumanIssuer.Token("human")).InitializeAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
        Assert.Equal("issuer_not_trusted", reply.Reason);
    }

    /// <summary>Expired, wrong-audience, forged-signature and symmetric tokens are all rejected.</summary>
    [Theory]
    [InlineData("expired")]
    [InlineData("audience")]
    [InlineData("forged")]
    [InlineData("hs256")]
    public async Task InvalidActorTokens_AreRejected(string kind)
    {
        var issuer = Gateway.AgentIssuer;
        var token = kind switch
        {
            "expired" => issuer.Token(AgentPrincipal, lifetime: TimeSpan.FromMinutes(-10)),
            "audience" => issuer.Token(AgentPrincipal, audience: "some-other-api"),
            "forged" => issuer.Token(AgentPrincipal, signingKey: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "attacker" }),
            _ => issuer.SymmetricToken(AgentPrincipal),
        };

        var reply = await new McpTestClient(Gateway.CreateClient(), token, Gateway.HumanIssuer.Token("human")).InitializeAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
        Assert.Equal("token_invalid", reply.Reason);
    }

    /// <summary>When the IdP metadata cannot be fetched, the gateway fails closed with 503.</summary>
    [Fact]
    public async Task IdpUnreachable_FailsClosed()
    {
        Gateway.IdpMetadata.Down = true;

        var reply = await Gateway.Agent(AgentPrincipal).InitializeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, reply.Status);
        Assert.Equal("issuer_metadata_unavailable", reply.Reason);
    }
}
