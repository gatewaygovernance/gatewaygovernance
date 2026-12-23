using System.Text.RegularExpressions;
using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Personas;

/// <summary>Who a persona serves.</summary>
public enum PersonaAudience
{
    /// <summary>The organisation's own workforce.</summary>
    Internal,

    /// <summary>Customers, members, patients, citizens or partners.</summary>
    External,
}

/// <summary>Whether grants may target the persona.</summary>
public enum PersonaStatus
{
    /// <summary>In use: grants may target it.</summary>
    Live,

    /// <summary>Defined but not yet in use: no grant may target it.</summary>
    Reserved,
}

/// <summary>
/// What a persona definition says, as written in <c>config/personas/*.yaml</c>.
/// </summary>
/// <param name="Id">Persona id carried in subject tokens (e.g. <c>pharmacy_user</c>).</param>
/// <param name="Name">Display name.</param>
/// <param name="Audience">Internal or external.</param>
/// <param name="IdentityProvider">Gateway identity provider whose tokens carry the persona, if fixed.</param>
/// <param name="Assurance">Assurance levels, if assessed.</param>
/// <param name="RegulatedCategories">Regulated data categories the persona may ever be granted.</param>
/// <param name="OwnerId">Person accountable for the persona.</param>
/// <param name="ReviewBy">Date the definition must be reviewed by.</param>
/// <param name="Status">Live or reserved.</param>
public sealed record PersonaDefinition(
    string Id,
    string Name,
    PersonaAudience Audience,
    string? IdentityProvider,
    AssuranceLevels? Assurance,
    IReadOnlyList<string> RegulatedCategories,
    Guid? OwnerId,
    DateOnly? ReviewBy,
    PersonaStatus Status);

/// <summary>
/// A persona: a class of people an agent acts for (ID-F02, persona-assurance, ADR-0012 decision 1). Personas belong to the
/// organisation, not to a regulation: compliance profiles only constrain them (assurance required for regulated
/// categories). Grants may target only usable personas, and only within the regulated categories a persona lists.
/// </summary>
public sealed partial class Persona : IAuditable
{
    /// <summary>Days past <see cref="ReviewBy"/> before an unreviewed persona stops being usable.</summary>
    public const int ReviewGraceDays = 30;

    private Persona()
    {
    }

    /// <summary>Persona id (primary key), as carried in subject tokens.</summary>
    public string Id { get; private set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Internal or external.</summary>
    public PersonaAudience Audience { get; private set; }

    /// <summary>Gateway identity provider whose tokens carry this persona, if fixed.</summary>
    public string? IdentityProvider { get; private set; }

    /// <summary>NIST SP 800-63 assurance levels, or <c>null</c> when not assessed.</summary>
    public AssuranceLevels? Assurance { get; private set; }

    /// <summary>Regulated data categories the persona may ever be granted.</summary>
    public List<string> RegulatedCategories { get; private set; } = [];

    /// <summary>Accountable person.</summary>
    public Guid? OwnerId { get; private set; }

    /// <summary>Date the definition must be reviewed by.</summary>
    public DateOnly? ReviewBy { get; private set; }

    /// <summary>Live or reserved.</summary>
    public PersonaStatus Status { get; private set; }

    /// <summary>Created from a compliance profile's persona list at migration; owner and assurance still to be set.</summary>
    public bool NeedsReview { get; private set; }

    /// <summary>Last change.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id;

    /// <summary>
    /// Defines a persona.
    /// </summary>
    /// <param name="definition">Definition.</param>
    /// <param name="compliance">Active compliance rules (known categories).</param>
    /// <param name="now">Current time.</param>
    /// <returns>The persona.</returns>
    public static Persona Define(PersonaDefinition definition, ComplianceContext compliance, DateTimeOffset now)
    {
        var persona = new Persona { Id = ValidId(definition.Id) };
        persona.Apply(definition, compliance, now);
        return persona;
    }

    /// <summary>
    /// Creates the record for a persona a compliance profile lists (ADR-0012 decision 11): live, so existing contracts
    /// keep working, reaching the regulated categories of the profiles that list it, and flagged for review.
    /// </summary>
    /// <param name="id">Persona id from the profile.</param>
    /// <param name="regulatedCategories">Regulated categories of the profiles that list it.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The persona.</returns>
    public static Persona FromProfile(string id, IEnumerable<string> regulatedCategories, DateTimeOffset now) => new()
    {
        Id = ValidId(id),
        Name = id,
        Audience = PersonaAudience.Internal,
        RegulatedCategories = [.. TextSets.Normalize(regulatedCategories.ToList())],
        Status = PersonaStatus.Live,
        NeedsReview = true,
        UpdatedAt = now,
    };

    /// <summary>
    /// Applies a new definition; clears <see cref="NeedsReview"/>.
    /// </summary>
    /// <param name="definition">Definition (its id must match).</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when anything changed.</returns>
    public bool Update(PersonaDefinition definition, ComplianceContext compliance, DateTimeOffset now)
    {
        if (ValidId(definition.Id) != Id) throw new DomainRuleException("persona.id_immutable", "A persona's id cannot change.");
        var before = ToAuditSnapshot().ToString();
        Apply(definition, compliance, now);
        return before != ToAuditSnapshot().ToString();
    }

    /// <summary>
    /// Returns whether grants may target the persona: live, and not more than <see cref="ReviewGraceDays"/> past its
    /// review date.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <param name="graceDays">Days past the review date the persona stays usable (the profile's <c>personaReviewGraceDays</c>).</param>
    /// <returns><c>true</c> when usable.</returns>
    public bool IsUsableAt(DateTimeOffset now, int graceDays = ReviewGraceDays) =>
        Status == PersonaStatus.Live && (ReviewBy is not { } due || DateOnly.FromDateTime(now.UtcDateTime) <= due.AddDays(graceDays));

    /// <inheritdoc />
    public object ToAuditSnapshot() => new
    {
        Id, Name, Audience, IdentityProvider, Assurance, RegulatedCategories = string.Join(',', RegulatedCategories), OwnerId, ReviewBy, Status, NeedsReview,
    };

    /// <summary>
    /// Validates and assigns a definition.
    /// </summary>
    private void Apply(PersonaDefinition definition, ComplianceContext compliance, DateTimeOffset now)
    {
        var categories = TextSets.Normalize(definition.RegulatedCategories);
        var notRegulated = categories.Where(c => !compliance.IsRegulated(c)).ToList();
        if (notRegulated.Count > 0)
        {
            throw new DomainRuleException("persona.category_not_regulated", $"Not a regulated category under the active profiles: {string.Join(", ", notRegulated)}.");
        }

        Name = Guard.NotBlank(definition.Name, "name");
        Audience = definition.Audience;
        IdentityProvider = Guard.Optional(definition.IdentityProvider);
        Assurance = definition.Assurance?.Validated();
        RegulatedCategories = [.. categories];
        OwnerId = definition.OwnerId;
        ReviewBy = definition.ReviewBy;
        Status = definition.Status;
        NeedsReview = false;
        UpdatedAt = now;
    }

    /// <summary>
    /// Returns a valid persona id.
    /// </summary>
    private static string ValidId(string id)
    {
        var trimmed = Guard.NotBlank(id, "id");
        return IdPattern().IsMatch(trimmed) ? trimmed : throw new DomainRuleException("validation.id_invalid", $"Persona id '{trimmed}' must be lower-case letters, digits, '_' or '-'.");
    }

    [GeneratedRegex("^[a-z][a-z0-9_-]{1,63}$")]
    private static partial Regex IdPattern();
}
