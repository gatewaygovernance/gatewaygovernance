using Registry.Domain.Contracts;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Contracts;

/// <summary>
/// ADR-0021: handoff routes are contract terms. Each names a granted persona once, with a role, a channel, an SLA in
/// range and a known fallback; when any is declared, every granted persona needs one.
/// </summary>
public sealed class ContractHandoffRouteTests
{
    private static readonly string[] Granted = ["pharmacy_user", "member"];

    /// <summary>Valid routes normalize; invalid ones are refused.</summary>
    [Fact]
    public void Routes_AreValidated()
    {
        var routes = ContractHandoffRoute.Normalize([Route("pharmacy_user", "HOLD"), Route("member", "close")], Granted);

        Assert.Equal(["hold", "close"], routes.Select(r => r.Fallback));
        Assert.Empty(ContractHandoffRoute.Normalize(null, Granted));
        Assertions.ViolatesRule("contract.handoff_fallback", () => ContractHandoffRoute.Normalize([Route("pharmacy_user", "forget")], ["pharmacy_user"]));
        Assertions.ViolatesRule("contract.handoff_sla", () => ContractHandoffRoute.Normalize([Route("pharmacy_user", "hold") with { AckMinutes = 0 }], ["pharmacy_user"]));
        Assertions.ViolatesRule("contract.handoff_duplicate", () => ContractHandoffRoute.Normalize([Route("member", "hold"), Route("member", "close")], ["member"]));
        Assertions.ViolatesRule("contract.handoff_persona_unknown", () => ContractHandoffRoute.Normalize([Route("visitor", "hold")], ["visitor_not_granted"]));
        Assertions.ViolatesRule("contract.handoff_missing", () => ContractHandoffRoute.Normalize([Route("pharmacy_user", "hold")], Granted));
    }

    /// <summary>
    /// A route.
    /// </summary>
    private static ContractHandoffRoute Route(string persona, string fallback) => new(persona, "support", "queue", 15, fallback);
}
