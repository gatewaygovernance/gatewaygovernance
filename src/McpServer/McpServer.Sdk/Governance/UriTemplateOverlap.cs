using System.Text.RegularExpressions;

namespace McpServer.Sdk.Governance;

/// <summary>
/// Decides whether two supported URI templates (literal text and <c>{name}</c> variables, each matching one segment)
/// can match the same URI. Startup refuses such a pair: which one serves a URI would depend on matching order, and the
/// resource authorized must be the resource read. Safe-value rules on variables are ignored, so the answer errs
/// towards overlap.
/// </summary>
public static partial class UriTemplateOverlap
{
    /// <summary>
    /// Returns whether some URI matches both templates.
    /// </summary>
    /// <param name="first">First template.</param>
    /// <param name="second">Second template.</param>
    /// <returns><c>true</c> when they overlap.</returns>
    public static bool Overlaps(string first, string second)
    {
        var a = Tokens(first);
        var b = Tokens(second);
        var seen = new HashSet<(int, int)>();
        var pending = new Stack<(int, int)>();
        pending.Push((0, 0));

        while (pending.TryPop(out var state))
        {
            if (!seen.Add(state)) continue;
            var (i, j) = state;
            if (i == a.Count * 2 && j == b.Count * 2) return true;
            foreach (var (left, nextI) in Moves(a, i))
            {
                foreach (var (right, nextJ) in Moves(b, j))
                {
                    if (!Compatible(left, right)) continue;
                    foreach (var ci in Closure(nextI))
                    {
                        foreach (var cj in Closure(nextJ)) pending.Push((ci, cj));
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Splits a template into tokens: a literal character, or <c>null</c> for a variable.
    /// </summary>
    private static List<char?> Tokens(string template)
    {
        var tokens = new List<char?>();
        var position = 0;
        foreach (Match match in Expression().Matches(template))
        {
            tokens.AddRange(template[position..match.Index].Select(c => (char?)c));
            tokens.Add(null);
            position = match.Index + match.Length;
        }

        tokens.AddRange(template[position..].Select(c => (char?)c));
        return tokens;
    }

    /// <summary>
    /// The states reachable without reading: state <c>2k</c> is before token <c>k</c>, <c>2k+1</c> is inside variable
    /// <c>k</c> after at least one character, which may end there.
    /// </summary>
    private static IEnumerable<int> Closure(int state)
    {
        yield return state;
        if (state % 2 == 1) yield return state + 1;
    }

    /// <summary>
    /// The characters a state may read (<c>null</c> for any segment character) and the state each leads to.
    /// </summary>
    private static IEnumerable<(char? Read, int Next)> Moves(List<char?> tokens, int state)
    {
        var index = state / 2;
        if (index >= tokens.Count) yield break;
        if (tokens[index] is { } literal)
        {
            if (state % 2 == 0) yield return (literal, state + 2);
            yield break;
        }

        yield return (null, (index * 2) + 1);
    }

    /// <summary>
    /// Whether a character exists that both reads accept.
    /// </summary>
    private static bool Compatible(char? left, char? right) =>
        left is { } l ? (right is { } r ? l == r : IsSegmentCharacter(l)) : right is not { } c || IsSegmentCharacter(c);

    /// <summary>
    /// Whether a variable may contain a character (anything but a separator).
    /// </summary>
    private static bool IsSegmentCharacter(char c) => c is not ('/' or '?' or '#' or '\\' or '{' or '}');

    /// <summary>A template expression.</summary>
    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Expression();
}
