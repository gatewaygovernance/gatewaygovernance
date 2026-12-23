namespace Platform.Controls.Catalog;

/// <summary>
/// One control or built-in protection.
/// </summary>
/// <param name="Key">Key used in controls files, profiles, policy and audit (e.g. <c>write-approval</c>).</param>
/// <param name="Fit">How closely it matches the first entry of <paramref name="References"/>.</param>
/// <param name="References">NIST SP 800-53 Rev. 5 control ids, primary first.</param>
/// <param name="FormerIds">Ids it had before ADR-0029, accepted with a warning for one release.</param>
public sealed record CatalogEntry(string Key, ControlFit Fit, IReadOnlyList<string> References, IReadOnlyList<string> FormerIds);
