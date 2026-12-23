using Registry.Domain.Common;
using Registry.Domain.People;
using Registry.Domain.Themes;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Import;

/// <summary>
/// Upserts people and business themes from an import document.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="lookup">Natural-key indexes.</param>
/// <param name="maySyncPeople">Whether the importer may set people's sign-in identity and active status (pipeline or identity administrator).</param>
internal sealed class DirectoryImporter(RegistryDbContext db, ImportLookup lookup, bool maySyncPeople)
{
    /// <summary>
    /// Creates or updates a person matched by email.
    /// </summary>
    /// <param name="item">Imported person.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="DomainRuleException">When the importer may not set the person's sign-in identity or active status.</exception>
    public ImportOutcome ApplyPerson(PersonImport item)
    {
        if (lookup.PeopleByEmail.TryGetValue(item.Email.Trim(), out var existing))
        {
            if (existing.ChangesIdentityOrStatus(item.IdentityProviderId, item.IdentityProviderSubject, item.Active)) RequirePeopleSync();
            return ImportSection.FromChange(
                existing.Update(item.DisplayName, item.Email, item.IdentityProviderId, item.IdentityProviderSubject, item.Active));
        }

        var person = new Person(item.DisplayName, item.Email, item.IdentityProviderId, item.IdentityProviderSubject, item.Active);
        if (person.IdentityProviderId is not null || person.IdentityProviderSubject is not null) RequirePeopleSync();
        db.Persons.Add(person);
        lookup.PeopleByEmail[person.Email] = person;
        return ImportOutcome.Created;
    }

    /// <summary>
    /// Creates or updates a theme matched by name, resolving and validating its parent.
    /// </summary>
    /// <param name="item">Imported theme.</param>
    /// <returns>The outcome.</returns>
    public ImportOutcome ApplyTheme(ThemeImport item)
    {
        Guid? parentId = string.IsNullOrWhiteSpace(item.Parent) ? null : lookup.ThemeId(item.Parent);

        if (lookup.ThemesByName.TryGetValue(item.Name.Trim(), out var existing))
        {
            new ThemeTree(lookup.ThemesByName.Values).EnsureValidParent(existing.Id, parentId);
            return ImportSection.FromChange(existing.Update(item.Name, parentId, item.Description));
        }

        var theme = new BusinessTheme(item.Name, parentId, item.Description);
        db.Themes.Add(theme);
        lookup.ThemesByName[theme.Name] = theme;
        return ImportOutcome.Created;
    }

    /// <summary>
    /// Refuses a sign-in identity or status change by an importer who cannot synchronise people.
    /// </summary>
    private void RequirePeopleSync()
    {
        if (!maySyncPeople)
        {
            throw new DomainRuleException("person.sync_required", "A person's sign-in identity and active status are set by the pipeline or an identity administrator.");
        }
    }
}
