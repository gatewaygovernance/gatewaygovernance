namespace Agent.Sdk.Handoff;

/// <summary>
/// What became of a staff member's acknowledgement or return of a handoff (AR-F14, AR-F15).
/// </summary>
public enum HandoffActionOutcome
{
    /// <summary>The action was recorded.</summary>
    Done,

    /// <summary>No handoff with this id is in a state the action applies to.</summary>
    Unknown,

    /// <summary>The caller is the person the handoff is for: no one acts on their own handoff.</summary>
    OwnHandoff,

    /// <summary>The caller's token does not carry the handoff's receiving role.</summary>
    RoleMissing,
}
