namespace Registry.Contracts.Models;

/// <summary>Request to register or update a model in the catalog (ADR-0016 decision 5).</summary>
/// <param name="VendorId">Vendor providing the model.</param>
/// <param name="ModelId">Provider's model identifier.</param>
/// <param name="Versions">Approved versions.</param>
/// <param name="DataClasses">Data classes the model may receive.</param>
/// <param name="RetentionDays">Provider retention in days (0 for none).</param>
/// <param name="TrainingOptOut">Whether the provider does not train on submitted data.</param>
/// <param name="OptOutEvidence">Opt-out evidence link.</param>
/// <param name="Status"><c>approved</c>, <c>restricted</c> or <c>retired</c>.</param>
public sealed record ModelRequest(
    Guid VendorId, string ModelId, IReadOnlyList<string> Versions, IReadOnlyList<string> DataClasses, int? RetentionDays, bool TrainingOptOut, string? OptOutEvidence, string Status);

/// <summary>A model in the catalog.</summary>
/// <param name="Key">Catalog key.</param>
/// <param name="VendorId">Vendor.</param>
/// <param name="ModelId">Provider's model id.</param>
/// <param name="Versions">Approved versions.</param>
/// <param name="DataClasses">Data classes it may receive.</param>
/// <param name="RetentionDays">Provider retention in days.</param>
/// <param name="TrainingOptOut">Training opt-out.</param>
/// <param name="OptOutEvidence">Opt-out evidence.</param>
/// <param name="Status">Routing status.</param>
/// <param name="UpdatedAt">Last change.</param>
public sealed record ModelResponse(
    string Key, Guid VendorId, string ModelId, IReadOnlyList<string> Versions, IReadOnlyList<string> DataClasses, int? RetentionDays, bool TrainingOptOut,
    string? OptOutEvidence, string Status, DateTimeOffset UpdatedAt);
