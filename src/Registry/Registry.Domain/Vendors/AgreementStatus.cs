namespace Registry.Domain.Vendors;

/// <summary>
/// Contractual status of a vendor agreement.
/// </summary>
public enum AgreementStatus
{
    /// <summary>Being negotiated; not in force.</summary>
    Draft,

    /// <summary>Executed; in force between its effective and expiry dates.</summary>
    Active,

    /// <summary>Ended early; never in force again.</summary>
    Terminated,
}
