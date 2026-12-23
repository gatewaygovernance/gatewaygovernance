using System.Text.RegularExpressions;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Architecture;

/// <summary>
/// Enforces ADR-0005: production code never names a specific regulation's vocabulary. Those terms belong in
/// compliance profile files; comments may cite them as examples.
/// </summary>
public sealed partial class RegulationNeutralityTests
{
    /// <summary>Regulation-specific identifiers that must not appear in code (case-insensitive, whole words).</summary>
    [GeneratedRegex(@"\b(phi|hipaa|baa|pci|glba|gdpr|sox|nist|800-53|fisma|fedramp)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RegulatedTerm();

    /// <summary>No non-comment line under <c>src/</c> contains a regulation-specific term.</summary>
    [Fact]
    public void SourceCode_ContainsNoRegulationSpecificIdentifiers()
    {
        var sourceRoot = Path.Combine(Profiles.Directory, "..", "..", "src");
        var offenders = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                           && !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"))
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (path, line, number: index + 1)))
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && RegulatedTerm().IsMatch(x.line))
            .Select(x => $"{Path.GetRelativePath(sourceRoot, x.path)}:{x.number}: {x.line.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0, "Regulation-specific terms found in code:\n" + string.Join('\n', offenders));
    }
}
