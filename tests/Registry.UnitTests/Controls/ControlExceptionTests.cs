using Registry.Domain.Controls;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Controls;

/// <summary>
/// Control exceptions (ADR-0011 decision 6): bounded expiry, separation of duties on approval, and a record covers only
/// the exact component, control and target it names, while approved and unexpired.
/// </summary>
public sealed class ControlExceptionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Expires = new(2026, 12, 1);

    /// <summary>Expiry must be within the limit; a target needs both kind and name; ids must be well formed.</summary>
    [Fact]
    public void Request_IsValidated()
    {
        Assertions.ViolatesRule("control_exception.expiry_out_of_range", () => Request(expiresOn: new DateOnly(2027, 6, 1)));
        Assertions.ViolatesRule("control_exception.expiry_out_of_range", () => Request(expiresOn: new DateOnly(2026, 11, 4)));
        Assertions.ViolatesRule("control_exception.target_invalid", () => Request(targetKind: "agents"));
        Assertions.ViolatesRule("control_exception.target_invalid", () => Request(targetKind: "tenants", targetName: "x"));
        Assertions.ViolatesRule("validation.controlId_invalid", () => Request(controlId: "hi05"));
    }

    /// <summary>The requester cannot approve their own exception (SP-06).</summary>
    [Fact]
    public void Approve_RequiresAnotherPerson() =>
        Assertions.ViolatesRule("sod.self_approval", () => Request().Approve("requester", Now));

    /// <summary>An approved record covers exactly what it names, until it expires or is revoked.</summary>
    [Fact]
    public void Covers_OnlyWhatItNames()
    {
        var exception = Request(targetKind: "servers", targetName: "vendor-docs");
        Assert.False(exception.Covers("mcp-gateway", "token-claim-screening", "servers", "vendor-docs", Expires, Now));

        exception.Approve("approver", Now);
        Assert.True(exception.Covers("mcp-gateway", "token-claim-screening", "servers", "vendor-docs", Expires, Now));
        Assert.False(exception.Covers("mcp-gateway", "token-claim-screening", "servers", "other", Expires, Now));
        Assert.False(exception.Covers("mcp-gateway", "token-scopes", "servers", "vendor-docs", Expires, Now));
        Assert.False(exception.Covers("registry", "token-claim-screening", "servers", "vendor-docs", Expires, Now));
        Assert.False(exception.Covers("mcp-gateway", "token-claim-screening", "servers", "vendor-docs", Expires.AddDays(1), Now));
        Assert.False(exception.Covers("mcp-gateway", "token-claim-screening", "servers", "vendor-docs", Expires, Now.AddDays(30)));

        exception.Revoke("approver", "fixed", Now);
        Assert.False(exception.Covers("mcp-gateway", "token-claim-screening", "servers", "vendor-docs", Expires, Now));
        Assertions.ViolatesRule("lifecycle.invalid_transition", () => exception.Revoke("approver", "again", Now));
    }

    /// <summary>A former id is stored as the current key, and a gateway that still claims the former id is confirmed.</summary>
    [Fact]
    public void FormerId_IsTheSameControl()
    {
        var exception = Request(controlId: "HI-05");
        exception.Approve("approver", Now);

        Assert.Equal("token-claim-screening", exception.ControlId);
        Assert.True(exception.Covers("mcp-gateway", "HI-05", null, null, Expires, Now));
        Assert.True(exception.Covers("mcp-gateway", "token-claim-screening", null, null, Expires, Now));
        Assert.False(exception.Covers("mcp-gateway", "EB-02", null, null, Expires, Now));
    }

    /// <summary>
    /// Requests an exception with defaults.
    /// </summary>
    private static ControlException Request(string controlId = "token-claim-screening", string? targetKind = null, string? targetName = null, DateOnly? expiresOn = null) =>
        ControlException.Request("EXC-2026-001", "mcp-gateway", controlId, targetKind, targetName, "Vendor docs carry public sample member ids.", expiresOn ?? Expires, 90, "requester", Now);
}
