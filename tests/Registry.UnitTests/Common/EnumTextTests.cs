using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Common;

/// <summary>
/// Enum parsing used by configuration and import files.
/// </summary>
public sealed class EnumTextTests
{
    /// <summary>kebab-case, snake_case and PascalCase all parse.</summary>
    [Theory]
    [InlineData("engineering-pipeline")]
    [InlineData("engineering_pipeline")]
    [InlineData("EngineeringPipeline")]
    public void Parse_AcceptsCommonCasings(string text) =>
        Assert.Equal(CreatedVia.EngineeringPipeline, EnumText.Parse<CreatedVia>(text, "createdVia"));

    /// <summary>Unknown values and numeric strings are rejected with a rule violation.</summary>
    [Theory]
    [InlineData("pipeline")]
    [InlineData("1")]
    [InlineData("")]
    public void Parse_RejectsUnknownValues(string text) =>
        Assertions.ViolatesRule("validation.createdVia_invalid", () => EnumText.Parse<CreatedVia>(text, "createdVia"));
}
