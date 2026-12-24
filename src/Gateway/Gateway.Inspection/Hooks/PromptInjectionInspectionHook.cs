using Gateway.Core.Inspection;
using Microsoft.Extensions.Options;
using Platform.Security.Injection;

namespace Gateway.Inspection.Hooks;

/// <summary>
/// Scans tool results for prompt injection aimed at the calling model (result-inspection, OWASP LLM01, plan item 4.5): instruction
/// overrides, tool-call coercion, exfiltration prompts, hidden or encoded payloads. The same industry-neutral scanner
/// screens tool descriptions at registration.
/// </summary>
/// <param name="options">Inspection options.</param>
public sealed class PromptInjectionInspectionHook(IOptions<InspectionOptions> options) : IInspectionHook
{
    private readonly PromptInjectionScanner _scanner = new();

    /// <inheritdoc />
    public string Name => "prompt-injection";

    /// <inheritdoc />
    public Task<IReadOnlyList<InspectionFinding>> InspectAsync(InspectionRequest request, CancellationToken cancellationToken)
    {
        var settings = options.Value.PromptInjection;
        if (!settings.Enabled) return Task.FromResult<IReadOnlyList<InspectionFinding>>([]);

        var findings = new List<InspectionFinding>();
        foreach (var segment in request.Segments)
        {
            var scan = _scanner.Scan(segment.Text, settings.Threshold);
            if (!scan.IsSuspicious) continue;
            findings.AddRange(scan.Findings.Select(f => new InspectionFinding(Name, f.RuleId, segment.Index, f.Index, f.Length, [], settings.Mode)));
        }

        return Task.FromResult<IReadOnlyList<InspectionFinding>>(findings);
    }
}
