using Registry.Contracts.Import;
using Registry.Domain.Common;

namespace Registry.Api.Application.Import;

/// <summary>
/// What happened to one imported item.
/// </summary>
internal enum ImportOutcome
{
    /// <summary>A new entity was created.</summary>
    Created,

    /// <summary>An existing entity changed.</summary>
    Updated,

    /// <summary>The existing entity already matched.</summary>
    Unchanged,
}

/// <summary>
/// Runs one section of an import document item by item, tallying outcomes and collecting per-item rule violations
/// so a single bad row is reported with its position instead of aborting at the first error.
/// </summary>
internal static class ImportSection
{
    /// <summary>
    /// Applies <paramref name="apply"/> to every item and returns the counts.
    /// </summary>
    /// <typeparam name="T">Item type.</typeparam>
    /// <param name="section">Section name used in error messages, e.g. <c>agents</c>.</param>
    /// <param name="items">Items to apply.</param>
    /// <param name="describe">Returns the item's natural key for error messages.</param>
    /// <param name="apply">Applies one item and reports the outcome.</param>
    /// <param name="errors">Collector for per-item errors.</param>
    /// <returns>Created / updated / unchanged counts.</returns>
    public static ImportCounts Run<T>(
        string section,
        IReadOnlyList<T> items,
        Func<T, string?> describe,
        Func<T, ImportOutcome> apply,
        List<string> errors)
    {
        var tally = new Dictionary<ImportOutcome, int>();
        for (var index = 0; index < items.Count; index++)
        {
            try
            {
                var outcome = apply(items[index]);
                tally[outcome] = tally.GetValueOrDefault(outcome) + 1;
            }
            catch (DomainRuleException ex)
            {
                errors.Add($"{section}[{index}] ({describe(items[index])}): {ex.Message}");
            }
        }

        return new ImportCounts(
            tally.GetValueOrDefault(ImportOutcome.Created),
            tally.GetValueOrDefault(ImportOutcome.Updated),
            tally.GetValueOrDefault(ImportOutcome.Unchanged));
    }

    /// <summary>
    /// Converts an update's "changed" flag into an outcome.
    /// </summary>
    /// <param name="changed">Whether the entity changed.</param>
    /// <returns><see cref="ImportOutcome.Updated"/> or <see cref="ImportOutcome.Unchanged"/>.</returns>
    public static ImportOutcome FromChange(bool changed) => changed ? ImportOutcome.Updated : ImportOutcome.Unchanged;

    /// <summary>
    /// Parses a <c>yyyy-MM-dd</c> date from an import document.
    /// </summary>
    /// <param name="value">Date text.</param>
    /// <param name="field">Field name for the error message.</param>
    /// <returns>The parsed date.</returns>
    /// <exception cref="DomainRuleException">When the text is not a valid date.</exception>
    public static DateOnly ParseDate(string? value, string field) =>
        DateOnly.TryParseExact(value?.Trim(), "yyyy-MM-dd", out var date)
            ? date
            : throw new DomainRuleException($"validation.{field}_invalid", $"'{value}' is not a valid {field} (expected yyyy-MM-dd).");
}
