namespace Registry.Domain.Common;

/// <summary>
/// A single machine-readable reason why a domain rule rejected an operation.
/// </summary>
/// <param name="Code">Stable dotted code clients can switch on, e.g. <c>risk.assessment_missing</c>.</param>
/// <param name="Message">Human-readable explanation of the violation.</param>
public sealed record GuardViolation(string Code, string Message);
