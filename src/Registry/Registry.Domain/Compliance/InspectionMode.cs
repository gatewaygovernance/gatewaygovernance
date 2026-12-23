namespace Registry.Domain.Compliance;

/// <summary>
/// How the gateway acts on a detector finding. Ordered from least to most strict so composition can take the maximum.
/// </summary>
public enum InspectionMode
{
    /// <summary>Inspect a probabilistic sample of results; never blocks.</summary>
    Sample = 0,

    /// <summary>Inspect every result, forward it, and raise an alert on findings.</summary>
    Flag = 1,

    /// <summary>Mask findings in the result and forward the remainder.</summary>
    Redact = 2,

    /// <summary>Withhold the result and return a structured error.</summary>
    Block = 3,
}
