using Registry.Domain.Common;

namespace Registry.Domain.Themes;

/// <summary>
/// A node in the business theme taxonomy (e.g. Claims, Prior Auth). Themes form a hierarchy so reports roll up.
/// </summary>
public sealed class BusinessTheme : IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private BusinessTheme()
    {
    }

    /// <summary>
    /// Creates a theme.
    /// </summary>
    /// <param name="name">Unique theme name.</param>
    /// <param name="parentThemeId">Parent theme, or <c>null</c> for a root theme.</param>
    /// <param name="description">Optional description.</param>
    public BusinessTheme(string name, Guid? parentThemeId, string? description)
    {
        Id = Guid.NewGuid();
        Update(name, parentThemeId, description);
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Unique theme name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Parent theme identifier, or <c>null</c> for a root theme.</summary>
    public Guid? ParentThemeId { get; private set; }

    /// <summary>Optional description.</summary>
    public string? Description { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Replaces the theme's details.
    /// </summary>
    /// <param name="name">Unique theme name.</param>
    /// <param name="parentThemeId">Parent theme identifier.</param>
    /// <param name="description">Optional description.</param>
    /// <returns><c>true</c> when any value changed.</returns>
    /// <exception cref="DomainRuleException">When the theme would be its own parent.</exception>
    public bool Update(string name, Guid? parentThemeId, string? description)
    {
        var normalizedName = Guard.NotBlank(name, "name");
        var normalizedDescription = Guard.Optional(description);
        if (parentThemeId == Id)
        {
            throw new DomainRuleException("theme.self_parent", "A theme cannot be its own parent.");
        }

        var changed = normalizedName != Name || parentThemeId != ParentThemeId || normalizedDescription != Description;
        Name = normalizedName;
        ParentThemeId = parentThemeId;
        Description = normalizedDescription;
        return changed;
    }

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, Name, ParentThemeId, Description };
}
