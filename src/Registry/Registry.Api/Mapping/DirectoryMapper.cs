using Registry.Contracts.People;
using Registry.Contracts.Themes;
using Registry.Domain.People;
using Registry.Domain.Themes;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps people and business themes to their API responses.
/// </summary>
public static class DirectoryMapper
{
    /// <summary>
    /// Maps a person to its response.
    /// </summary>
    /// <param name="person">Domain person.</param>
    /// <returns>The API response.</returns>
    public static PersonResponse ToResponse(this Person person) => new(
        person.Id, person.DisplayName, person.Email, person.IdentityProviderId, person.IdentityProviderSubject, person.Active);

    /// <summary>
    /// Maps a business theme to its response.
    /// </summary>
    /// <param name="theme">Domain theme.</param>
    /// <returns>The API response.</returns>
    public static ThemeResponse ToResponse(this BusinessTheme theme) => new(theme.Id, theme.Name, theme.ParentThemeId, theme.Description);
}
