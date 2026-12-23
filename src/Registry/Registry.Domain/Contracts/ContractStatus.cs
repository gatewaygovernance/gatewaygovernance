namespace Registry.Domain.Contracts;

/// <summary>
/// Workflow state of an access-contract version (RG-F03). Whether an approved version is in force is derived from its
/// effective window and version number, not stored.
/// </summary>
public enum ContractStatus
{
    /// <summary>Being authored; grants may change.</summary>
    Draft,

    /// <summary>Submitted; awaiting compliance review. Grants are frozen from here on.</summary>
    PendingReview,

    /// <summary>Compliance-reviewed; awaiting approval.</summary>
    Reviewed,

    /// <summary>Approved; enforceable within its effective window.</summary>
    Approved,

    /// <summary>Rejected at review or approval; terminal.</summary>
    Rejected,

    /// <summary>Withdrawn after approval; terminal and never enforceable again.</summary>
    Revoked,
}
