namespace Registry.Contracts.Personas;

/// <summary>NIST SP 800-63 assurance levels, each 1–3.</summary>
/// <param name="Ial">Identity assurance level.</param>
/// <param name="Aal">Authenticator assurance level.</param>
/// <param name="Fal">Federation assurance level.</param>
public sealed record AssuranceDto(int Ial, int Aal, int Fal);

/// <summary>Request to define or update a persona (ADR-0012), normally applied from <c>config/personas</c>.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Audience"><c>internal</c> or <c>external</c>.</param>
/// <param name="IdentityProvider">Gateway identity provider whose tokens carry the persona, if fixed.</param>
/// <param name="Assurance">Assurance levels, if assessed.</param>
/// <param name="RegulatedCategories">Regulated categories the persona may ever be granted.</param>
/// <param name="OwnerId">Accountable person.</param>
/// <param name="ReviewBy">Date the definition must be reviewed by.</param>
/// <param name="Status"><c>live</c> or <c>reserved</c>.</param>
public sealed record PersonaRequest(
    string Name,
    string Audience,
    string? IdentityProvider,
    AssuranceDto? Assurance,
    IReadOnlyList<string>? RegulatedCategories,
    Guid? OwnerId,
    DateOnly? ReviewBy,
    string Status);

/// <summary>A persona.</summary>
/// <param name="Id">Persona id.</param>
/// <param name="Name">Display name.</param>
/// <param name="Audience">Internal or external.</param>
/// <param name="IdentityProvider">Identity provider, if fixed.</param>
/// <param name="Assurance">Assurance levels, if assessed.</param>
/// <param name="RegulatedCategories">Regulated categories it may be granted.</param>
/// <param name="OwnerId">Accountable person.</param>
/// <param name="ReviewBy">Review date.</param>
/// <param name="Status">Live or reserved.</param>
/// <param name="NeedsReview">Created from a profile and not yet reviewed.</param>
/// <param name="Usable">Whether grants may target it now.</param>
/// <param name="UpdatedAt">Last change.</param>
public sealed record PersonaResponse(
    string Id,
    string Name,
    string Audience,
    string? IdentityProvider,
    AssuranceDto? Assurance,
    IReadOnlyList<string> RegulatedCategories,
    Guid? OwnerId,
    DateOnly? ReviewBy,
    string Status,
    bool NeedsReview,
    bool Usable,
    DateTimeOffset UpdatedAt);
