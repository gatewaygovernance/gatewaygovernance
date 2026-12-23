using System.Text.Json.Nodes;
using Gateway.Core.Integrations;
using Gateway.TestSupport;
using Platform.Configuration;
using Platform.Policy.Client.Files;
using Platform.Security.Manifests;

namespace Gateway.UnitTests.Policy;

/// <summary>
/// The standalone gateway (ADR-0011 decision 4): YAML is read with its types, a policy file compiles into effective
/// policies with the registry's reference checks, capabilities are pinned to their reviewed definitions, and the
/// policy source must be named explicitly.
/// </summary>
public sealed class PolicyFileTests
{
    private const string Minimal = """
        servers:
          - key: orders-mcp
            endpoint: https://orders.test/mcp
            version: 1.0.0
            tokenAudience: api://orders
            credentialForwarding: token-exchange
            handlesRegulatedData: false
            tools:
              - name: order_status
                description: Returns an order's status.
                inputSchema: { type: object, properties: { orderId: { type: string } }, required: [orderId] }
                dataClasses: [orders]
                sensitiveCategories: []
                attested: true
        agents:
          - externalKey: support
            principalId: spn-support
            environment: prod
            grants:
              - { persona: agent, serverKey: orders-mcp, toolName: order_status, dataClasses: [orders], callsPerMinute: 10 }
        """;

    /// <summary>Plain scalars keep their types; quoted scalars stay text.</summary>
    [Fact]
    public void YamlJson_TypesPlainScalars()
    {
        var node = YamlJson.Parse("a: true\nb: 42\nc: '42'\nd: ~\ne: 1.5\nf: text\ng: [1, x]", "test")!;

        Assert.Equal("""{"a":true,"b":42,"c":"42","d":null,"e":1.5,"f":"text","g":[1,"x"]}""", node.ToJsonString());
        Assert.Throws<FormatException>(() => YamlJson.Parse("a: [", "bad.yaml"));
    }

    /// <summary>A minimal file compiles; defaults fill name, state and id; the tool is pinned to its definition.</summary>
    [Fact]
    public void Compile_BuildsPolicy_AndPinsTools()
    {
        var policy = PolicyFileCompiler.Compile(Minimal, "test.yaml")["spn-support"];
        var tool = Assert.Single(Assert.Single(policy.Servers).Tools);

        Assert.Equal(("support", "support", "active", "prod"), (policy.ExternalKey, policy.AgentName, policy.LifecycleState, policy.Environment));
        Assert.Equal(policy.AgentId, PolicyFileCompiler.Compile(Minimal, "again.yaml")["spn-support"].AgentId);
        Assert.Equal(ToolManifestHash.Compute(tool.Name, tool.Description, tool.InputSchema, tool.OutputSchema), tool.ManifestHash);
        Assert.Equal("object", JsonNode.Parse(tool.InputSchema)!["type"]!.GetValue<string>());
    }

    /// <summary>Unknown servers or capabilities, duplicate principals and missing fields are reported together.</summary>
    [Fact]
    public void Compile_ReportsEveryProblem()
    {
        var invalid = Minimal
            .Replace("toolName: order_status", "toolName: order_cancel", StringComparison.Ordinal)
            + """

                  - externalKey: support-2
                    principalId: spn-support
                    environment: prod
                  - externalKey: missing-principal
                    environment: prod
                """;

        var error = Assert.Throws<InvalidOperationException>(() => PolicyFileCompiler.Compile(invalid, "bad.yaml")).Message;

        Assert.Contains("has no tool 'order_cancel'", error, StringComparison.Ordinal);
        Assert.Contains("principal 'spn-support' is listed more than once", error, StringComparison.Ordinal);
        Assert.Contains("externalKey, principalId and environment are required", error, StringComparison.Ordinal);
    }

    /// <summary>The shipped example compiles.</summary>
    [Fact]
    public void ShippedExample_Compiles() =>
        Assert.Single(PolicyFileCompiler.Compile(File.ReadAllText(RepositoryPaths.Resolve("config", "policy", "effective-policy.example.yaml")), "example"));

    /// <summary>The policy source is required and must not contradict the registry settings.</summary>
    /// <param name="policy">Integrations:Policy.</param>
    /// <param name="file">Integrations:PolicyFile.</param>
    /// <param name="registryUrl">Registry:BaseUrl.</param>
    /// <param name="error">Expected error fragment, or <c>null</c> when valid.</param>
    [Theory]
    [InlineData(null, null, "https://registry", "is required")]
    [InlineData("registry", null, null, "Registry:BaseUrl is not set")]
    [InlineData("file", null, null, "PolicyFile is required")]
    [InlineData("file", "/p.yaml", "https://registry", "remove one")]
    [InlineData("ldap", null, null, "is not 'registry' or 'file'")]
    [InlineData("registry", null, "https://registry", null)]
    [InlineData("file", "/p.yaml", null, null)]
    public void Integrations_AreExplicit(string? policy, string? file, string? registryUrl, string? error)
    {
        var integrations = new GatewayIntegrations { Policy = policy, PolicyFile = file };

        if (error is null)
        {
            integrations.Validate(registryUrl);
            return;
        }

        Assert.Contains(error, Assert.Throws<InvalidOperationException>(() => integrations.Validate(registryUrl)).Message, StringComparison.Ordinal);
    }
}
