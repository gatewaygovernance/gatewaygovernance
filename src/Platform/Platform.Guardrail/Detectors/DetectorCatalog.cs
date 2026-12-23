namespace Platform.Guardrail.Detectors;

/// <summary>
/// A detector pack defined in configuration: finding kinds and their regular expressions.
/// </summary>
/// <param name="Id">Pack id.</param>
/// <param name="Patterns">Finding kind to pattern.</param>
public sealed record CustomPack(string Id, IReadOnlyDictionary<string, string> Patterns);

/// <summary>
/// The detector packs a component can run: built-in packs plus packs defined in configuration. A profile that asks for
/// a pack not listed here cannot be satisfied, and inspection fails closed.
/// </summary>
public sealed class DetectorCatalog
{
    private readonly Dictionary<string, ISensitiveDataDetector> _detectors = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the catalog.
    /// </summary>
    /// <param name="customPacks">Packs defined in configuration.</param>
    /// <exception cref="InvalidOperationException">When a pack id is defined twice.</exception>
    public DetectorCatalog(IEnumerable<CustomPack>? customPacks = null)
    {
        IEnumerable<ISensitiveDataDetector> all =
        [
            new PaymentCardDetector(),
            new FinancialAccountDetector(),
            new HealthRecordDetector(),
            new HealthIdentifierDetector(),
            new CommonPiiDetector(),
            new GovernmentIdDetector(),
            .. (customPacks ?? []).Select(p => new ConfiguredPatternDetector(p.Id, p.Patterns.Select(x => (x.Key, x.Value)))),
        ];
        foreach (var detector in all)
        {
            if (!_detectors.TryAdd(detector.Pack, detector)) throw new InvalidOperationException($"Detector pack '{detector.Pack}' is defined more than once.");
        }
    }

    /// <summary>Pack ids available.</summary>
    public IReadOnlyCollection<string> Packs => _detectors.Keys;

    /// <summary>
    /// Returns a pack's detector.
    /// </summary>
    /// <param name="pack">Pack id.</param>
    /// <returns>The detector, or <c>null</c> when this component does not have the pack.</returns>
    public ISensitiveDataDetector? Find(string pack) => _detectors.GetValueOrDefault(pack);
}
