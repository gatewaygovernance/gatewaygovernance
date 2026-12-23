using Gateway.Core.Errors;
using Gateway.Core.Inspection;
using Platform.Guardrail.Detectors;

namespace Gateway.Inspection.Hooks;

/// <summary>
/// Runs the detector packs the active compliance profiles require (result-inspection, plan items 4.2–4.3). A finding is a
/// <b>leak</b> when it is unclassified or reveals any data class the caller's persona is not granted for this tool;
/// granted data passes (the same result passes for one persona and is blocked for another). The mode is the stricter of
/// the profile default and the tool's override.
/// </summary>
/// <param name="catalog">Available detector packs.</param>
public sealed class SensitiveDataInspectionHook(DetectorCatalog catalog) : IInspectionHook
{
    /// <inheritdoc />
    public string Name => "sensitive-data";

    /// <inheritdoc />
    public Task<IReadOnlyList<InspectionFinding>> InspectAsync(InspectionRequest request, CancellationToken cancellationToken)
    {
        var findings = new List<InspectionFinding>();
        foreach (var rule in request.Compliance.Detectors)
        {
            var mode = InspectionModes.Strictest(InspectionModes.Parse(rule.Mode), request.ToolMode);
            if (mode == InspectionMode.Sample && !request.Sampled) continue;

            var detector = catalog.Find(rule.Pack)
                           ?? throw GatewayRejection.Unavailable(GatewayReasons.InspectionUnavailable, $"Detector pack '{rule.Pack}' required by the compliance profiles is not available.");
            foreach (var segment in request.Segments)
            {
                foreach (var span in detector.Detect(segment.Text))
                {
                    var classes = rule.Findings.GetValueOrDefault(span.Kind) ?? [];
                    var leak = classes.Count == 0 || classes.Any(c => !request.GrantedDataClasses.Contains(c));
                    findings.Add(new InspectionFinding(rule.Pack, span.Kind, segment.Index, span.Start, span.Length, classes, leak ? mode : null));
                }
            }
        }

        return Task.FromResult<IReadOnlyList<InspectionFinding>>(findings);
    }
}
