using Microsoft.EntityFrameworkCore;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Domain.People;
using Registry.Domain.Themes;
using Registry.Domain.Vendors;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Import;

/// <summary>
/// Natural-key indexes over existing and newly imported entities, so later sections of a document can reference
/// entities created earlier in the same import.
/// </summary>
internal sealed class ImportLookup
{
    /// <summary>People by lower-case email.</summary>
    public Dictionary<string, Person> PeopleByEmail { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Themes by name.</summary>
    public Dictionary<string, BusinessTheme> ThemesByName { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Vendors by name.</summary>
    public Dictionary<string, Vendor> VendorsByName { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Agents by external key.</summary>
    public Dictionary<string, Agent> AgentsByKey { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Loads every existing person, theme, vendor and agent as tracked entities.
    /// </summary>
    /// <param name="db">Registry database context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The populated lookup.</returns>
    public static async Task<ImportLookup> LoadAsync(RegistryDbContext db, CancellationToken cancellationToken)
    {
        var lookup = new ImportLookup();
        foreach (var person in await db.Persons.ToListAsync(cancellationToken)) lookup.PeopleByEmail[person.Email] = person;
        foreach (var theme in await db.Themes.ToListAsync(cancellationToken)) lookup.ThemesByName[theme.Name] = theme;
        foreach (var vendor in await db.Vendors.ToListAsync(cancellationToken)) lookup.VendorsByName[vendor.Name] = vendor;
        foreach (var agent in await db.Agents.ToListAsync(cancellationToken)) lookup.AgentsByKey[agent.ExternalKey] = agent;
        return lookup;
    }

    /// <summary>
    /// Resolves an active sponsor by email.
    /// </summary>
    /// <param name="email">Sponsor email.</param>
    /// <returns>The sponsor's id.</returns>
    /// <exception cref="DomainRuleException">When no active person has that email.</exception>
    public Guid SponsorId(string email) =>
        PeopleByEmail.TryGetValue(email.Trim(), out var person) && person.Active
            ? person.Id
            : throw new DomainRuleException("reference.sponsor_invalid", $"Sponsor '{email}' is not an existing, active person.");

    /// <summary>
    /// Resolves an optional person by email.
    /// </summary>
    /// <param name="email">Email, or null.</param>
    /// <param name="role">Role name used in the error message.</param>
    /// <returns>The person's id, or <c>null</c> when no email was given.</returns>
    /// <exception cref="DomainRuleException">When an email is given but unknown.</exception>
    public Guid? OptionalPersonId(string? email, string role) =>
        string.IsNullOrWhiteSpace(email) ? null
        : PeopleByEmail.TryGetValue(email.Trim(), out var person) ? person.Id
        : throw new DomainRuleException($"reference.{role}_not_found", $"The {role} '{email}' does not exist.");

    /// <summary>
    /// Resolves a theme by name.
    /// </summary>
    /// <param name="name">Theme name.</param>
    /// <returns>The theme's id.</returns>
    /// <exception cref="DomainRuleException">When the theme is unknown.</exception>
    public Guid ThemeId(string name) =>
        ThemesByName.TryGetValue(name.Trim(), out var theme)
            ? theme.Id
            : throw new DomainRuleException("reference.theme_not_found", $"Theme '{name}' does not exist.");

    /// <summary>
    /// Resolves a vendor by name.
    /// </summary>
    /// <param name="name">Vendor name.</param>
    /// <returns>The vendor's id.</returns>
    /// <exception cref="DomainRuleException">When the vendor is unknown.</exception>
    public Guid VendorId(string name) =>
        VendorsByName.TryGetValue(name.Trim(), out var vendor)
            ? vendor.Id
            : throw new DomainRuleException("reference.vendor_not_found", $"Vendor '{name}' does not exist.");
}
