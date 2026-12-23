using System.Text.RegularExpressions;

namespace Platform.Security.Injection;

/// <summary>
/// One prompt-injection heuristic: a pattern, the attack category it indicates, and how much it contributes to the score.
/// </summary>
/// <param name="Id">Stable rule id reported in findings, e.g. <c>override.ignore-instructions</c>.</param>
/// <param name="Category">Attack category (instruction-override, tool-coercion, exfiltration, hidden-content, role-marker, encoded-payload).</param>
/// <param name="Pattern">Compiled pattern.</param>
/// <param name="Weight">Score contribution when matched (1-10).</param>
public sealed record InjectionRule(string Id, string Category, Regex Pattern, int Weight);
