namespace Registry.Domain.Compliance;

/// <summary>
/// Ordered data sensitivity scale shared by all compliance profiles. Higher values are more sensitive.
/// </summary>
public enum SensitivityLevel
{
    /// <summary>Freely publishable information.</summary>
    Public = 0,

    /// <summary>Internal business information with low impact if disclosed.</summary>
    Internal = 1,

    /// <summary>Information whose disclosure causes material harm.</summary>
    Confidential = 2,

    /// <summary>Regulated or highly sensitive information (e.g. PHI, PAN, NPI).</summary>
    Restricted = 3,
}
