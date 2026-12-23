using Registry.Domain.Catalog;
using Registry.Domain.Contracts;
using Registry.Domain.Risk;
using Registry.UnitTests.TestSupport;

namespace Registry.UnitTests.Catalog;

/// <summary>
/// ADR-0013 slice 1: tools declare whether they write, which data classes they write and a default rate; undeclared
/// counts as a non-idempotent write; the action axis and re-tiering use it.
/// </summary>
public sealed class ToolMetadataTests
{
    private static readonly RiskDeclaration Read = new("read", "person", "internal");
    private readonly CatalogFixture _fixture = new();

    /// <summary>The action follows the declaration, worst case when undeclared.</summary>
    [Fact]
    public void Action_FollowsDeclaration()
    {
        Assert.Equal(ToolActions.Read, Tool(writes: false).Action);
        Assert.Equal(ToolActions.Write, Tool(writes: true, idempotent: true).Action);
        Assert.Equal(ToolActions.Irreversible, Tool(writes: true).Action);
        Assert.Equal(ToolActions.Irreversible, Tool(writes: null).Action);
        Assert.Equal(["claims"], Tool(writes: null).EffectiveWrittenClasses);
        Assert.Empty(Tool(writes: false).EffectiveWrittenClasses);
    }

    /// <summary>Written classes must be declared data classes, and a read-only tool writes none.</summary>
    [Fact]
    public void WrittenClasses_AreValidated()
    {
        Assertions.ViolatesRule("catalog.written_class_undeclared", () => Tool(writes: true, written: ["claims", "clinical"]));
        Assertions.ViolatesRule("catalog.read_only_writes", () => Tool(writes: false, written: ["claims"]));
        Assertions.ViolatesRule("validation.defaultCallsPerMinute_out_of_range", () => Tool(writes: false, rate: 0));
    }

    /// <summary>A granted writing tool raises the action axis; adding one to a contract needs a re-tier.</summary>
    [Fact]
    public void WritingTool_RaisesActionAndRequiresRetier()
    {
        var server = McpServer.Register(
            CatalogFixture.ServerKey,
            _fixture.Definition() with
            {
                Tools = [CatalogFixture.Tool(CatalogFixture.PhiTool, ["claims"]), CatalogFixture.Tool("claims_update", ["claims"]) with { Writes = true, DataClassesWritten = ["claims"] }],
            },
            _fixture.Compliance,
            _fixture.Policy,
            _fixture.Now);
        var references = _fixture.References(server);
        var previous = _fixture.Terms().Grants;
        var widened = previous.Append(new ContractGrant("pharmacy_user", CatalogFixture.ServerKey, "claims_update", ["claims"], null)).ToList();

        Assert.Equal(1, RiskAxisCalculator.Compute(previous, references, [], Read, _fixture.Compliance).Action);
        Assert.Equal(4, RiskAxisCalculator.Compute(widened, references, [], Read, _fixture.Compliance).Action);
        var violation = Assert.Single(Retiering.Evaluate(previous, widened, references, [], 1, null, _fixture.Compliance));
        Assert.Contains("writing tools claims-mcp/claims_update", violation.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Builds a tool with the given metadata.
    /// </summary>
    private McpTool Tool(bool? writes, bool? idempotent = null, string[]? written = null, int? rate = null) =>
        McpTool.From(
            CatalogFixture.Tool(CatalogFixture.PhiTool, ["claims"]) with { Writes = writes, Idempotent = idempotent, DataClassesWritten = written, DefaultCallsPerMinute = rate },
            _fixture.Compliance);
}
