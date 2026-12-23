namespace Platform.Audit;

/// <summary>
/// How a sink writes events on the wire.
/// </summary>
public enum EventFormat
{
    /// <summary>The platform's own schema, <c>audit-event.v1</c> (docs/schemas). The only format of the audit record.</summary>
    Native,

    /// <summary>OCSF 1.9.0 (<see cref="Ocsf.OcsfEvent"/>), for SIEMs that normalize to the Open Cybersecurity Schema Framework.</summary>
    Ocsf,
}
