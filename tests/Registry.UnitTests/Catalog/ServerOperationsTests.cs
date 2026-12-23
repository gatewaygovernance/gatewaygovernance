using Registry.Domain.Catalog;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Catalog;

/// <summary>
/// ADR-0013 slice 3: operations fields, egress rules and per-server bounds are validated and normalized.
/// </summary>
public sealed class ServerOperationsTests
{
    /// <summary>Runbooks are HTTPS; empty operations are none.</summary>
    [Fact]
    public void Operations_AreValidated()
    {
        Assert.Null(ServerOperations.Normalize(new ServerOperations(" ", null)));
        Assert.Equal("pager: claims", ServerOperations.Normalize(new ServerOperations(null, " pager: claims "))!.OnCall);
        Assertions.ViolatesRule("catalog.runbook_invalid", () => ServerOperations.Normalize(new ServerOperations("http://wiki/runbook", null)));
    }

    /// <summary>Egress hosts, ports and CIDRs are checked, lower-cased, sorted and de-duplicated.</summary>
    [Fact]
    public void Egress_IsNormalized()
    {
        var rules = EgressRule.Normalize([new EgressRule("B.example.com", 443, null), new EgressRule("a.example.com", 443, "203.0.113.0/24"), new EgressRule("b.example.com", 443, null)]);

        Assert.Equal([new EgressRule("a.example.com", 443, "203.0.113.0/24"), new EgressRule("b.example.com", 443, null)], rules);
        Assertions.ViolatesRule("catalog.egress_cidr_invalid", () => EgressRule.Normalize([new EgressRule("a.example.com", 443, "300.0.0.0/8")]));
        Assertions.ViolatesRule("catalog.egress_host_invalid", () => EgressRule.Normalize([new EgressRule("not a host", 443, null)]));
        Assertions.ViolatesRule("validation.egress.port_out_of_range", () => EgressRule.Normalize([new EgressRule("a.example.com", 0, null)]));
    }

    /// <summary>Bounds are range-checked; an empty declaration is none.</summary>
    [Fact]
    public void Bounds_AreRangeChecked()
    {
        Assert.Null(ServerBounds.Normalize(new ServerBounds(null, null, null)));
        Assertions.ViolatesRule("validation.bounds.timeoutSeconds_out_of_range", () => ServerBounds.Normalize(new ServerBounds(0, null, null)));
        Assertions.ViolatesRule("validation.bounds.maxResponseBytes_out_of_range", () => ServerBounds.Normalize(new ServerBounds(null, 10, null)));
    }
}
