namespace Platform.Controls.Catalog;

/// <summary>
/// How closely a control matches the text of its primary NIST SP 800-53 control.
/// </summary>
public enum ControlFit
{
    /// <summary>It does what the NIST text says, for the systems it covers.</summary>
    Exact,

    /// <summary>It does part of what the text says, or does it at one point only.</summary>
    Partial,

    /// <summary>The intent is related, but the text does not describe this behaviour.</summary>
    Broad,
}
