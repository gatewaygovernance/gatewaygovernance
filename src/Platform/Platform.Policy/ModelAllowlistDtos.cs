namespace Platform.Policy;

/// <summary>The models an agent identity may route to (LG-09).</summary>
/// <param name="PrincipalId">Agent identity principal.</param>
/// <param name="Models">Allowed models.</param>
public sealed record ModelAllowlist(string PrincipalId, IReadOnlyList<AllowedModel> Models);

/// <summary>One allowed model.</summary>
/// <param name="Key">Catalog key.</param>
/// <param name="ModelId">Provider's model id.</param>
/// <param name="Versions">Approved versions.</param>
/// <param name="RetentionDays">Provider retention in days.</param>
/// <param name="DataClasses">Data classes the model is approved for (data-model-fit compares prompt findings with them).</param>
public sealed record AllowedModel(string Key, string ModelId, IReadOnlyList<string> Versions, int? RetentionDays, IReadOnlyList<string>? DataClasses = null);
