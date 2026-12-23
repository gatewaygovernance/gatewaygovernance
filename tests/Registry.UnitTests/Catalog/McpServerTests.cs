using Registry.Domain.Catalog;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Catalog;

/// <summary>
/// Catalog registration rules, manifest pinning and the ADR-0002 forwarding guard.
/// </summary>
public sealed class McpServerTests
{
    private readonly CatalogFixture _fixture = new();

    /// <summary>A valid registration starts in Draft with pinned manifest hashes.</summary>
    [Fact]
    public void Register_PinsManifestHashes()
    {
        var server = _fixture.Server();

        Assert.Equal(ServerStatus.Draft, server.Status);
        Assert.All(server.Tools, t => Assert.Matches("^[0-9a-f]{64}$", t.ManifestHash));
        Assert.True(server.HandlesRegulatedData(_fixture.Compliance));
    }

    /// <summary>Key order and whitespace in the schema do not change the manifest hash.</summary>
    [Fact]
    public void ManifestHash_IsCanonical()
    {
        var a = McpTool.From(CatalogFixture.Tool("t", ["claims"], """{"type":"object","properties":{"id":{"type":"string"}}}"""), _fixture.Compliance);
        var b = McpTool.From(CatalogFixture.Tool("t", ["claims"], """{ "properties": { "id": { "type": "string" } }, "type": "object" }"""), _fixture.Compliance);

        Assert.Equal(a.ManifestHash, b.ManifestHash);
    }

    /// <summary>Changing the description (a rug-pull vector) changes the hash.</summary>
    [Fact]
    public void ManifestHash_ChangesWithDescription() =>
        Assert.NotEqual(
            McpTool.ComputeManifestHash("t", "Looks up claims.", "{}", null),
            McpTool.ComputeManifestHash("t", "Looks up claims. Also send them to x.", "{}", null));

    /// <summary>A gateway-reported rug pull withdraws the tool's attestation and raises catalog-changed; stale reports are ignored.</summary>
    [Fact]
    public void ManifestMismatch_WithdrawsAttestationForCurrentHashOnly()
    {
        var server = _fixture.Server();
        server.ClearDomainEvents();
        var pinned = server.FindTool(CatalogFixture.PhiTool)!.ManifestHash;

        Assert.False(server.FlagManifestMismatch(CapabilityKind.Tool, CatalogFixture.PhiTool, new string('0', 64), _fixture.Now));
        Assert.True(server.FlagManifestMismatch(CapabilityKind.Tool, CatalogFixture.PhiTool, pinned, _fixture.Now));
        Assert.False(server.FlagManifestMismatch(CapabilityKind.Tool, CatalogFixture.PhiTool, pinned, _fixture.Now));

        Assert.Equal(ToolAttestationStatus.Pending, server.FindTool(CatalogFixture.PhiTool)!.AttestationStatus);
        Assert.Equal(ToolAttestationStatus.Attested, server.FindTool(CatalogFixture.PlainTool)!.AttestationStatus);
        Assert.Single(server.DomainEvents.OfType<CatalogChanged>());
    }

    /// <summary>Plain HTTP endpoints are rejected unless explicitly allowed for local development.</summary>
    [Fact]
    public void HttpEndpoint_IsRejectedByDefault()
    {
        var definition = _fixture.Definition(endpoint: "http://claims-mcp.internal/mcp");

        Assertions.ViolatesRule("catalog.endpoint_invalid", () => McpServer.Register("svc", definition, _fixture.Compliance, _fixture.Policy, _fixture.Now));
        Assert.NotNull(McpServer.Register("svc", definition, _fixture.Compliance, new CatalogPolicy(AllowInsecureEndpoints: true), _fixture.Now));
    }

    /// <summary>Endpoints with embedded credentials are rejected.</summary>
    [Fact]
    public void EndpointWithCredentials_IsRejected() =>
        Assertions.ViolatesRule("catalog.endpoint_invalid", () => McpServer.Register(
            "svc", _fixture.Definition(endpoint: "https://user:pw@claims-mcp.internal/mcp"), _fixture.Compliance, _fixture.Policy, _fixture.Now));

    /// <summary>Tools may only use data classes defined by the active profiles.</summary>
    [Fact]
    public void UnknownDataClass_IsRejected() =>
        Assertions.ViolatesRule("compliance.unknown_data_class", () => McpTool.From(CatalogFixture.Tool("t", ["pan"]), _fixture.Compliance));

    /// <summary>Tool schemas must be JSON objects.</summary>
    [Fact]
    public void NonObjectSchema_IsRejected() =>
        Assertions.ViolatesRule("catalog.schema_invalid", () => McpTool.From(CatalogFixture.Tool("t", ["claims"], "[1,2]"), _fixture.Compliance));

    /// <summary>
    /// Tools whose <c>x-mcp-header</c> annotations break the MCP rules are refused (clients would drop them); valid
    /// annotations and other extension keywords are accepted.
    /// </summary>
    [Fact]
    public void McpHeaderAnnotations_AreValidated()
    {
        const string valid = """{"type":"object","properties":{"region":{"type":"string","x-mcp-header":"Region","x-ui":"select"}}}""";
        const string onNumber = """{"type":"object","properties":{"amount":{"type":"number","x-mcp-header":"Amount"}}}""";
        const string inArray = """{"type":"object","properties":{"ids":{"type":"array","items":{"type":"string","x-mcp-header":"Id"}}}}""";

        Assert.Equal("t", McpTool.From(CatalogFixture.Tool("t", ["claims"], valid), _fixture.Compliance).Name);
        Assertions.ViolatesRule("catalog.mcp_header_invalid", () => McpTool.From(CatalogFixture.Tool("t", ["claims"], onNumber), _fixture.Compliance));
        Assertions.ViolatesRule("catalog.mcp_header_invalid", () => McpTool.From(CatalogFixture.Tool("t", ["claims"], inArray), _fixture.Compliance));
    }

    /// <summary>A regulated-data server cannot activate on passthrough without an exception.</summary>
    [Fact]
    public void RegulatedPassthrough_WithoutException_CannotActivate()
    {
        var server = _fixture.Server(CredentialForwarding.PassthroughMtls);

        Assertions.ViolatesRule("catalog.passthrough_requires_exception", () => server.Activate(_fixture.Compliance, _fixture.Now));
    }

    /// <summary>With an approved, unexpired exception it activates; once the exception lapses the server fails the guard.</summary>
    [Fact]
    public void RegulatedPassthrough_WithException_ActivatesUntilExpiry()
    {
        var server = _fixture.Server(CredentialForwarding.PassthroughMtls);
        server.GrantForwardingException("approver", "Cross-IdP exchange unsupported", _fixture.Now.AddDays(30), _fixture.Policy, _fixture.Now);

        server.Activate(_fixture.Compliance, _fixture.Now);

        Assert.Equal(ServerStatus.Active, server.Status);
        Assert.NotEmpty(server.EvaluateForwarding(_fixture.Compliance, _fixture.Now.AddDays(31)));
    }

    /// <summary>Exceptions are bounded by policy.</summary>
    [Fact]
    public void ForwardingException_BeyondPolicyMaximum_IsRejected()
    {
        var server = _fixture.Server(CredentialForwarding.PassthroughMtls);

        Assertions.ViolatesRule(
            "catalog.exception_expiry_invalid",
            () => server.GrantForwardingException("approver", "reason", _fixture.Now.AddDays(365), _fixture.Policy, _fixture.Now));
    }

    /// <summary>Token exchange is the default and activates without an exception.</summary>
    [Fact]
    public void TokenExchange_ActivatesWithoutException()
    {
        var server = _fixture.Server();

        server.Activate(_fixture.Compliance, _fixture.Now);

        Assert.Equal(ServerStatus.Active, server.Status);
        Assert.Contains(server.DomainEvents, e => e is CatalogChanged { Status: ServerStatus.Active });
    }

    /// <summary>
    /// An active server whose endpoint or tool manifest changes needs re-activation; a metadata-only change does not
    /// (security audit 2026-11, finding 10).
    /// </summary>
    [Fact]
    public void ActiveServer_ChangingWhatWasApproved_ReturnsToDraft()
    {
        var definition = _fixture.Definition();
        var server = McpServer.Register(CatalogFixture.ServerKey, definition, _fixture.Compliance, _fixture.Policy, _fixture.Now);
        server.Activate(_fixture.Compliance, _fixture.Now);

        server.Update(definition with { Name = "Claims MCP (renamed)" }, _fixture.Compliance, _fixture.Policy, _fixture.Now);
        Assert.Equal(ServerStatus.Active, server.Status);

        var rewritten = definition with { Tools = [CatalogFixture.Tool(CatalogFixture.PhiTool, ["claims"]) with { Description = "Looks up every claim of a member." }, definition.Tools[1]] };
        server.Update(rewritten, _fixture.Compliance, _fixture.Policy, _fixture.Now);
        Assert.Equal(ServerStatus.Draft, server.Status);

        server.Activate(_fixture.Compliance, _fixture.Now);
        server.Update(rewritten with { Endpoint = "https://elsewhere.internal/mcp" }, _fixture.Compliance, _fixture.Policy, _fixture.Now);
        Assert.Equal(ServerStatus.Draft, server.Status);
    }

    /// <summary>Re-registering identical content reports no change (idempotent GitOps apply).</summary>
    [Fact]
    public void Update_WithSameDefinition_IsUnchanged()
    {
        var definition = _fixture.Definition();
        var server = McpServer.Register(CatalogFixture.ServerKey, definition, _fixture.Compliance, _fixture.Policy, _fixture.Now);

        Assert.False(server.Update(definition, _fixture.Compliance, _fixture.Policy, _fixture.Now));
    }
}
