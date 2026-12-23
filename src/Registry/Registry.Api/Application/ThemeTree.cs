using Registry.Domain.Common;
using Registry.Domain.Themes;

namespace Registry.Api.Application;

/// <summary>
/// In-memory view of the business theme hierarchy, used for cycle prevention and report roll-ups.
/// </summary>
public sealed class ThemeTree
{
    private readonly IReadOnlyDictionary<Guid, BusinessTheme> _themes;
    private readonly ILookup<Guid?, BusinessTheme> _children;

    /// <summary>
    /// Builds the tree from all themes.
    /// </summary>
    /// <param name="themes">Every theme in the registry.</param>
    public ThemeTree(IEnumerable<BusinessTheme> themes)
    {
        var list = themes.ToList();
        _themes = list.ToDictionary(t => t.Id);
        _children = list.ToLookup(t => t.ParentThemeId);
    }

    /// <summary>All themes keyed by id.</summary>
    public IReadOnlyDictionary<Guid, BusinessTheme> Themes => _themes;

    /// <summary>
    /// Returns the theme and every descendant theme id.
    /// </summary>
    /// <param name="themeId">Root of the subtree.</param>
    /// <returns>The ids in the subtree.</returns>
    public IReadOnlyCollection<Guid> SelfAndDescendants(Guid themeId)
    {
        var result = new HashSet<Guid>();
        var pending = new Stack<Guid>([themeId]);
        while (pending.TryPop(out var current))
        {
            if (!result.Add(current)) continue;
            foreach (var child in _children[current]) pending.Push(child.Id);
        }

        return result;
    }

    /// <summary>
    /// Ensures a proposed parent exists and would not create a cycle.
    /// </summary>
    /// <param name="themeId">Theme being created or updated.</param>
    /// <param name="parentThemeId">Proposed parent, or <c>null</c> for a root theme.</param>
    /// <exception cref="DomainRuleException">When the parent is unknown or is the theme itself or one of its descendants.</exception>
    public void EnsureValidParent(Guid themeId, Guid? parentThemeId)
    {
        if (parentThemeId is not { } parentId) return;

        if (!_themes.ContainsKey(parentId))
        {
            throw new DomainRuleException("theme.parent_not_found", $"Parent theme '{parentId}' does not exist.");
        }

        if (SelfAndDescendants(themeId).Contains(parentId))
        {
            throw new DomainRuleException("theme.cycle", "A theme cannot be nested under itself or one of its descendants.");
        }
    }
}
