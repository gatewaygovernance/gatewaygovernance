namespace Platform.Controls.Loading;

/// <summary>
/// A component's controls file as written (<c>controls/{component}.yaml</c>, ADR-0011 decision 1). Values are kept as
/// text so validation can report every mistake, not only the first.
/// </summary>
public sealed class ControlsDocument
{
    /// <summary>Component the file is for; must match the component reading it.</summary>
    public string? Component { get; set; }

    /// <summary>Compliance profiles whose control requirements apply.</summary>
    public List<string> Profiles { get; set; } = [];

    /// <summary>Component-wide entries by control id.</summary>
    public Dictionary<string, ControlEntryDocument> Controls { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Per-target entries: target kind, then target name, then control id.</summary>
    public Dictionary<string, Dictionary<string, Dictionary<string, ControlOverrideDocument>>> Overrides { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A component-wide control entry.
/// </summary>
public sealed class ControlEntryDocument
{
    /// <summary>Mode name (<c>enforce</c>, <c>audit</c>, <c>off</c>); the declared default when omitted.</summary>
    public string? Mode { get; set; }

    /// <summary>Exception justifying a mode below the default.</summary>
    public ControlExceptionDocument? Exception { get; set; }

    /// <summary>Why the control permanently does not apply (only with <c>mode: off</c>).</summary>
    public string? NotApplicable { get; set; }

    /// <summary>Control-specific settings, bound to the control's settings type.</summary>
    public Dictionary<string, object?>? Settings { get; set; }

    /// <summary>Whether policy (a contract's shadow period) may lower the control to audit for an agent.</summary>
    public bool? AllowPolicyOverrides { get; set; }
}

/// <summary>
/// A per-target control entry.
/// </summary>
public sealed class ControlOverrideDocument
{
    /// <summary>Mode name.</summary>
    public string? Mode { get; set; }

    /// <summary>Exception justifying a mode below the component's.</summary>
    public ControlExceptionDocument? Exception { get; set; }

    /// <summary>Why the control permanently does not apply to this target (only with <c>mode: off</c>).</summary>
    public string? NotApplicable { get; set; }
}

/// <summary>
/// An exception as written: <c>{ id: EXC-2026-014, expires: 2027-01-31 }</c>.
/// </summary>
public sealed class ControlExceptionDocument
{
    /// <summary>Exception record id.</summary>
    public string? Id { get; set; }

    /// <summary>Last day the exception applies (<c>yyyy-MM-dd</c>, UTC).</summary>
    public string? Expires { get; set; }
}
