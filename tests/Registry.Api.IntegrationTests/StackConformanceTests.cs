using System.Net;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Platform.Policy;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Catalog;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0013 slice 2 through the API: the approved-stack policy refuses non-conforming servers at activation, always
/// refuses an unnegotiable protocol, a trusted build key's signature over the manifest digest is recorded, and the
/// report lists every server's result.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class StackConformanceTests(PostgresFixture postgres) : RegistryTestBase(postgres), IDisposable
{
    private static readonly ServerStackDto Approved = new("modelcontextprotocol-csharp", "2.2.0", "1.4.0", "2026-07-28");

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _directory = Directory.CreateTempSubdirectory("stack-policy-").FullName;

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> ConfigurationOverrides
    {
        get
        {
            var policy = Path.Combine(_directory, "approved-stack.yaml");
            File.WriteAllText(policy, """
                effectiveFrom: 2026-01-01
                protocolVersions: [2026-07-28, 2025-06-18]
                sdks:
                  - { name: modelcontextprotocol-csharp, minVersion: 2.0.0 }
                scaffolds: { minVersion: 1.2.0 }
                agentSdks:
                  - { name: agent-sdk, minVersion: 3.0.0 }
                """);
            var key = Path.Combine(_directory, "ci.pem");
            File.WriteAllText(key, _key.ExportSubjectPublicKeyInfoPem());
            return new Dictionary<string, string?>
            {
                ["Catalog:ApprovedStackPath"] = policy,
                ["Catalog:Attestation:TrustedKeys:ci-2026"] = key,
            };
        }
    }

    /// <summary>A non-conforming or unnegotiable server cannot be activated; a conforming one can.</summary>
    [Fact]
    public async Task Activation_FollowsPolicy()
    {
        var owner = await Scenario.PersonAsync("owner-stack@example.test");

        await Register("old-sdk", owner.Id, Approved with { SdkVersion = "1.9.0" });
        await Register("old-protocol", owner.Id, Approved with { ProtocolVersion = "2024-11-05" });
        await Register("approved", owner.Id, Approved);

        await AssertRefused("old-sdk", "catalog.stack_nonconforming");
        await AssertRefused("old-protocol", "catalog.protocol_refused");
        await As(TestUsers.Approver).SendOkAsync<McpServerResponse>(HttpMethod.Post, "/v1/catalog/servers/approved/activate");

        var report = await As(TestUsers.Reader).SendOkAsync<List<StackConformanceDto>>(HttpMethod.Get, "/v1/reports/stack-conformance");
        Assert.Equal(("non-conforming", false), Row(report, "old-sdk"));
        Assert.Equal(("protocol-refused", false), Row(report, "old-protocol"));
        Assert.Equal(("conforming", true), Row(report, "approved"));
        Assert.Equal(["approved"], (await As(TestUsers.Reader).SendOkAsync<List<McpServerResponse>>(HttpMethod.Get, "/v1/catalog/servers?scaffoldVersion=1.4.0&sdkVersion=2.2.0")).Where(s => s.Key == "approved").Select(s => s.Key));
    }

    /// <summary>Agent runtimes are reported against the agent SDKs; approved-agent-stack audits by default, so activation still succeeds.</summary>
    [Fact]
    public async Task AgentRuntimes_AreReported()
    {
        var agent = await Scenario.ActiveAgentAsync("runtime", "spn-runtime");

        var report = await As(TestUsers.Reader).SendOkAsync<List<AgentRuntimeConformanceDto>>(HttpMethod.Get, "/v1/reports/agent-runtime-conformance");

        var row = report.Single(r => r.AgentKey == agent.ExternalKey);
        Assert.Equal("non-conforming", row.Result);
        Assert.Contains(row.Reasons, r => r.Contains("No SDK", StringComparison.Ordinal));
    }

    /// <summary>A signature by a trusted key over the registered digest is recorded; a forged one is not.</summary>
    [Fact]
    public async Task ManifestSignature_IsVerified()
    {
        var owner = await Scenario.PersonAsync("owner-signed@example.test");
        var unsigned = await Register("signed", owner.Id, Approved);
        Assert.Null(unsigned.SignatureKeyId);

        var forged = await Register("signed", owner.Id, Approved, Sign("signed", new string('0', 64)));
        Assert.Null(forged.SignatureKeyId);
        var signed = await Register("signed", owner.Id, Approved, Sign("signed", unsigned.ManifestDigest!));
        Assert.Equal("ci-2026", signed.SignatureKeyId);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// Registers a server with the given stack.
    /// </summary>
    private Task<McpServerResponse> Register(string key, Guid owner, ServerStackDto stack, string? signature = null) =>
        As(TestUsers.Pipeline).SendOkAsync<McpServerResponse>(
            HttpMethod.Put, $"/v1/catalog/servers/{key}", ScenarioBuilder.ServerRequest(owner) with { Stack = stack, ManifestSignature = signature });

    /// <summary>
    /// Asserts activation is refused with the code.
    /// </summary>
    private async Task AssertRefused(string key, string code)
    {
        var response = await As(TestUsers.Approver).SendAsync(HttpMethod.Post, $"/v1/catalog/servers/{key}/activate");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(code, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Signs a manifest digest as the build pipeline would.
    /// </summary>
    private string Sign(string server, string digest) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Claims = new Dictionary<string, object> { ["server"] = server, ["digest"] = digest },
        SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(_key) { KeyId = "ci-2026" }, SecurityAlgorithms.EcdsaSha256),
    });

    /// <summary>
    /// Returns a server's result and routability.
    /// </summary>
    private static (string, bool) Row(IEnumerable<StackConformanceDto> report, string key) =>
        report.Where(r => r.Key == key).Select(r => (r.Result, r.Routable)).Single();
}
