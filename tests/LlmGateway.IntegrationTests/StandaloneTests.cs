using Microsoft.Extensions.DependencyInjection;
using System.Net;
using LlmGateway.IntegrationTests.Infrastructure;
using LlmGateway.Pipeline.Credentials;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// ADR-0017 decision 11: without the registry, policy and model allowlists come from the policy file and virtual keys
/// from a mounted file of key hashes; enforcement is unchanged.
/// </summary>
public sealed class StandaloneTests
{
    private const string Key = "mcpk_standalone_0123456789";

    /// <summary>
    /// The admin plane shows the effective controls and bindings to MFA administrators only, never provider credentials,
    /// and only on the admin listener: a data-plane request naming the admin port in its Host header is 404.
    /// </summary>
    [Fact]
    public async Task AdminPlane_RequiresTheRoleAndMfa()
    {
        using var gateway = new LlmGatewayFactory();
        var admin = gateway.Listener(LlmGatewayFactory.AdminPort);
        string Token(params string[] amr) => gateway.AdminIssuer.Token("admin-1", LlmGatewayFactory.AdminAudience, new Dictionary<string, object> { ["roles"] = new[] { "LlmGateway.Admin" }, ["amr"] = amr });

        var controls = await admin.SendAsync("/admin/v1/controls", Token("pwd", "mfa"));
        Assert.Equal(HttpStatusCode.OK, controls.StatusCode);
        Assert.Contains("contract-authorization", await controls.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var bindings = await (await admin.SendAsync("/admin/v1/bindings", Token("mfa"))).Content.ReadAsStringAsync();
        Assert.Contains(LlmGatewayFactory.ChatModel, bindings, StringComparison.Ordinal);
        Assert.DoesNotContain(LlmGatewayFactory.ProviderKey, bindings, StringComparison.Ordinal);
        Assert.DoesNotContain("model-key", bindings, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.SendAsync("/admin/v1/controls", Token("pwd"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.SendAsync("/admin/v1/controls", "mcpk_not_an_admin")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await gateway.CreateClient().SendAsync("/admin/v1/controls", Token("mfa"))).StatusCode);
        var spoofed = gateway.Listener(LlmGatewayFactory.DataPlanePort, $"x:{LlmGatewayFactory.AdminPort}");
        Assert.Equal(HttpStatusCode.NotFound, (await spoofed.SendAsync("/admin/v1/controls", Token("mfa"))).StatusCode);
    }

    /// <summary>The admin JWT scheme is never the default, so model calls do not depend on the admin IdP.</summary>
    [Fact]
    public async Task AdminScheme_IsNotTheDefault()
    {
        using var gateway = new LlmGatewayFactory();
        var schemes = gateway.Services.GetRequiredService<Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider>();

        Assert.Null(await schemes.GetDefaultAuthenticateSchemeAsync());
        Assert.NotNull(await schemes.GetSchemeAsync(LlmGateway.Host.LlmAdmin.Scheme));
    }

    /// <summary>A key from the key file routes to the models the policy file lists, and nothing else.</summary>
    [Fact]
    public async Task FileSources_EnforceWithoutTheRegistry()
    {
        var directory = Directory.CreateTempSubdirectory("llm-gw-standalone").FullName;
        try
        {
            var policyFile = Path.Combine(directory, "policy.yaml");
            File.WriteAllText(policyFile, $"""
                agents:
                  - externalKey: agent-standalone
                    principalId: spn-standalone
                    environment: prod
                    riskTier: 2
                    models:
                      - key: {LlmGatewayFactory.ChatModel}
                        modelId: vendor-chat-large
                        versions: ["{LlmGatewayFactory.ChatVersion}"]
                        dataClasses: [claims]
                """);
            var keyFile = Path.Combine(directory, "keys.yaml");
            File.WriteAllText(keyFile, $"""
                keys:
                  - sha256: {VirtualKey.Hash(Key)}
                    principalId: spn-standalone
                    environment: prod
                    expires: {DateTimeOffset.UtcNow.AddDays(30):O}
                """);

            using var gateway = new LlmGatewayFactory(new Dictionary<string, string?>
            {
                ["Integrations:Policy"] = "file",
                ["Integrations:PolicyFile"] = policyFile,
                ["Integrations:Credentials"] = "file",
                ["Integrations:CredentialsFile"] = keyFile,
                ["Registry:BaseUrl"] = string.Empty,
            });
            var client = gateway.CreateClient();

            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync("/v1/chat/completions", Key, LlmTestAgents.Chat(LlmGatewayFactory.EmbedModel))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync("/v1/chat/completions", "mcpk_other", LlmTestAgents.Chat())).StatusCode);
            Assert.Equal(0, gateway.Registry.IntrospectionCalls);
            Assert.Single(gateway.Models.Received);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
