using Registry.Domain.Catalog;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Catalog;

/// <summary>
/// Gateway-injected third-party credentials (ID-07): registered by reference only, valid only with gateway-injected
/// forwarding, and under the same regulated-data exception rule as passthrough.
/// </summary>
public sealed class InjectedCredentialTests
{
    private readonly CatalogFixture _fixture = new();

    /// <summary>A gateway-injected server registers with its credential reference, normalized.</summary>
    [Fact]
    public void GatewayInjected_WithCredential_Registers()
    {
        var server = Register(Credential() with { Scheme = "  Bearer " });

        Assert.Equal(CredentialForwarding.GatewayInjected, server.Forwarding);
        Assert.Equal(("saas-crm-api-key", "Bearer"), (server.InjectedCredential!.SecretRef, server.InjectedCredential.Scheme));
    }

    /// <summary>The credential and the strategy go together.</summary>
    [Fact]
    public void Credential_AndStrategy_MustMatch()
    {
        Assertions.ViolatesRule("catalog.credential_missing", () => Register(null));
        Assertions.ViolatesRule(
            "catalog.credential_unexpected",
            () => McpServer.Register(CatalogFixture.ServerKey, _fixture.Definition() with { InjectedCredential = Credential() }, _fixture.Compliance, _fixture.Policy, _fixture.Now));
    }

    /// <summary>Secret references cannot be paths, and protocol or identity headers cannot carry a credential.</summary>
    /// <param name="secretRef">Secret reference.</param>
    /// <param name="header">Header.</param>
    /// <param name="code">Expected rule.</param>
    [Theory]
    [InlineData("../etc/passwd", "X-Api-Key", "catalog.secret_ref_invalid")]
    [InlineData("Upper-Case", "X-Api-Key", "catalog.secret_ref_invalid")]
    [InlineData("saas-key", "X-Subject-Token", "catalog.credential_header_invalid")]
    [InlineData("saas-key", "Mcp-Session-Id", "catalog.credential_header_invalid")]
    [InlineData("saas-key", "Bad Header", "catalog.credential_header_invalid")]
    public void InvalidReferenceOrHeader_IsRejected(string secretRef, string header, string code) =>
        Assertions.ViolatesRule(code, () => Register(Credential() with { SecretRef = secretRef, HeaderName = header }));

    /// <summary>Rotation must be scheduled and the ID-02 deviation recorded.</summary>
    [Fact]
    public void RotationAndDeviation_AreRequired()
    {
        Assertions.ViolatesRule("validation.rotationDays_out_of_range", () => Register(Credential() with { RotationDays = 0 }));
        Assertions.ViolatesRule("validation.deviationReference_required", () => Register(Credential() with { DeviationReference = " " }));
    }

    /// <summary>A regulated-data server cannot activate with an injected credential unless it holds an unexpired exception.</summary>
    [Fact]
    public void RegulatedInjected_RequiresException()
    {
        var server = Register(Credential());

        Assertions.ViolatesRule("catalog.injected_requires_exception", () => server.Activate(_fixture.Compliance, _fixture.Now));

        server.GrantForwardingException("approver", "Vendor API accepts keys only", _fixture.Now.AddDays(30), _fixture.Policy, _fixture.Now);
        server.Activate(_fixture.Compliance, _fixture.Now);
        Assert.Equal(ServerStatus.Active, server.Status);
    }

    /// <summary>
    /// Registers the fixture server with gateway-injected forwarding.
    /// </summary>
    private McpServer Register(InjectedCredential? credential) =>
        McpServer.Register(
            CatalogFixture.ServerKey,
            _fixture.Definition(CredentialForwarding.GatewayInjected) with { InjectedCredential = credential },
            _fixture.Compliance,
            _fixture.Policy,
            _fixture.Now);

    /// <summary>
    /// A valid credential reference.
    /// </summary>
    private static InjectedCredential Credential() =>
        new("saas-crm-api-key", "Authorization", "Bearer", Guid.NewGuid(), 90, "DL-0042");
}
