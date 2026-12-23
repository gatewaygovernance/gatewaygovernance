namespace Registry.Contracts.Import;

/// <summary>Created / updated / unchanged counts for one entity type in an import.</summary>
/// <param name="Created">Entities created.</param>
/// <param name="Updated">Entities changed.</param>
/// <param name="Unchanged">Entities already matching the document.</param>
public sealed record ImportCounts(int Created, int Updated, int Unchanged);

/// <summary>Outcome of a bulk import. Imports are atomic: when <see cref="Errors"/> is non-empty nothing was saved.</summary>
/// <param name="DryRun">Whether the import was a dry run (nothing saved).</param>
/// <param name="Applied">Whether changes were saved.</param>
/// <param name="Persons">Person counts.</param>
/// <param name="Themes">Theme counts.</param>
/// <param name="Vendors">Vendor counts.</param>
/// <param name="Agents">Agent counts.</param>
/// <param name="Errors">Per-item errors that prevented the import.</param>
public sealed record ImportResult(
    bool DryRun,
    bool Applied,
    ImportCounts Persons,
    ImportCounts Themes,
    ImportCounts Vendors,
    ImportCounts Agents,
    IReadOnlyList<string> Errors);
