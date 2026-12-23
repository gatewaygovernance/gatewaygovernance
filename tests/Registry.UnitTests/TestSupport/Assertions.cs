using Registry.Domain.Common;

namespace Registry.UnitTests.TestSupport;

/// <summary>
/// Assertion helpers for domain rule violations.
/// </summary>
public static class Assertions
{
    /// <summary>
    /// Asserts that the action throws a <see cref="DomainRuleException"/> containing the given violation code.
    /// </summary>
    /// <param name="code">Expected violation code.</param>
    /// <param name="action">Action under test.</param>
    /// <returns>The exception, for further assertions.</returns>
    public static DomainRuleException ViolatesRule(string code, Action action)
    {
        var exception = Assert.Throws<DomainRuleException>(action);
        Assert.Contains(exception.Violations, v => v.Code == code);
        return exception;
    }
}
