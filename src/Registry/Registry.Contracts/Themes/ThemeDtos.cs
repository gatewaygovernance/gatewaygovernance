namespace Registry.Contracts.Themes;

/// <summary>Request body to create or update a business theme.</summary>
/// <param name="Name">Unique theme name.</param>
/// <param name="ParentThemeId">Parent theme, or <c>null</c> for a root.</param>
/// <param name="Description">Optional description.</param>
public sealed record ThemeRequest(string Name, Guid? ParentThemeId, string? Description);

/// <summary>A business theme as returned by the API.</summary>
/// <param name="Id">Theme id.</param>
/// <param name="Name">Theme name.</param>
/// <param name="ParentThemeId">Parent theme.</param>
/// <param name="Description">Description.</param>
public sealed record ThemeResponse(Guid Id, string Name, Guid? ParentThemeId, string? Description);
