using Platform.Security.Injection;
using Registry.Contracts.Catalog;
using Registry.Domain.Common;

namespace Registry.Api.Application.Catalog;

/// <summary>
/// Screens capability metadata for prompt injection before it can be registered (tool poisoning, result-inspection). Tool, prompt
/// and resource descriptions, schemas and argument descriptions are read by the model on every discovery call, so any
/// heuristic match blocks registration until the owner rewrites the text. This is deliberately stricter than result
/// inspection. (Rendered prompt text is not part of the registration; it is inspected on every <c>prompts/get</c>.)
/// </summary>
/// <param name="scanner">Prompt-injection scanner.</param>
public sealed class ToolDescriptionScreen(PromptInjectionScanner scanner)
{
    /// <summary>
    /// Scans every declared capability's model-visible metadata.
    /// </summary>
    /// <param name="request">Registration request.</param>
    /// <exception cref="DomainRuleException">Listing each capability and the rules it matched.</exception>
    public void Screen(McpServerRequest request)
    {
        var metadata = (request.Tools ?? []).Select(t => ("tool", t.Name, string.Join('\n', t.Description, t.InputSchema, t.OutputSchema)))
            .Concat((request.Prompts ?? []).Select(p => ("prompt", p.Name, string.Join('\n', [p.Description, .. (p.Arguments ?? []).Select(a => $"{a.Name}: {a.Description}")]))))
            .Concat((request.Resources ?? []).Select(r => ("resource", r.Name, string.Join('\n', r.Description, r.Uri, r.UriTemplate))));

        var violations = new List<GuardViolation>();
        foreach (var (kind, name, text) in metadata)
        {
            var result = scanner.Scan(text, PromptInjectionScanner.StrictThreshold);
            if (result.IsSuspicious)
            {
                violations.Add(new GuardViolation(
                    $"catalog.{kind}_metadata_suspicious",
                    $"The {kind} '{name}' metadata matches prompt-injection heuristics: {string.Join(", ", result.RuleIds)}."));
            }
        }

        DomainRuleException.ThrowIfAny(violations);
    }
}
