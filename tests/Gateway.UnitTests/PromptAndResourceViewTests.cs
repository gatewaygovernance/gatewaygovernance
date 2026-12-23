using System.Text.Json.Nodes;
using Gateway.Inspection;
using Gateway.Policy.Authorization;
using Gateway.TestSupport;
using Platform.Policy;

namespace Gateway.UnitTests;

/// <summary>
/// What an agent may see and read among prompts and resources, and what of their output is inspected.
/// </summary>
public sealed class PromptAndResourceViewTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    /// <summary>Grants are per kind: a tool grant never exposes a prompt or resource of the same name, and vice versa.</summary>
    [Fact]
    public void Grants_ArePerKind()
    {
        var policy = TestPolicies.ClaimsAgent("spn") with { Grants = [new PolicyGrantDto(TestPolicies.Persona, TestPolicies.ServerKey, "summarize_claim", ["claims"], null)] };

        Assert.Null(new PromptView(policy, TestPolicies.Persona, Now).Find("summarize_claim"));
        Assert.NotNull(new PromptView(policy with { Grants = [TestPolicies.Grant(TestCatalog.SummarizeClaim)] }, TestPolicies.Persona, Now).Find("summarize_claim"));
        Assert.Null(new PromptView(policy with { Grants = [TestPolicies.Grant(TestCatalog.SummarizeClaim)] }, "other_persona", Now).Find("summarize_claim"));
    }

    /// <summary>Unattested entries and entries whose data classes are not all granted stay invisible.</summary>
    [Fact]
    public void UnattestedOrUnderGranted_AreInvisible()
    {
        var unattested = TestPolicies.Server() with { Resources = [TestCatalog.ClaimRecord with { Attested = false }] };
        var policy = TestPolicies.ClaimsAgent("spn") with { Servers = [unattested], Grants = [TestPolicies.Grant(TestCatalog.ClaimRecord)] };
        var underGranted = TestPolicies.ClaimsAgent("spn") with { Grants = [TestPolicies.Grant(TestCatalog.ClaimRecord) with { DataClasses = [] }] };

        Assert.Null(new ResourceView(policy, TestPolicies.Persona, Now).Match("claims://claims/C1"));
        Assert.Null(new ResourceView(underGranted, TestPolicies.Persona, Now).Match("claims://claims/C1"));
    }

    /// <summary>A URI two granted templates could serve is refused rather than guessed; a static match wins over templates.</summary>
    [Fact]
    public void AmbiguousUris_AreRefused()
    {
        var other = TestCatalog.Resource("claim_any", null, "claims://claims/{id}", ["claims"]);
        var exact = TestCatalog.Resource("claim_c1", "claims://claims/C1", null, ["claims"]);
        var server = TestPolicies.Server() with { Resources = [TestCatalog.ClaimRecord, other, exact] };
        var policy = TestPolicies.ClaimsAgent("spn") with
        {
            Servers = [server],
            Grants = [TestPolicies.Grant(TestCatalog.ClaimRecord), TestPolicies.Grant(other), TestPolicies.Grant(exact)],
        };
        var view = new ResourceView(policy, TestPolicies.Persona, Now);

        Assert.Null(view.Match("claims://claims/C2"));
        Assert.Equal("claim_c1", view.Match("claims://claims/C1")!.Entry.Name);
    }

    /// <summary>Everything a rendered prompt shows the model is inspected; binary resource contents are counted, not skipped silently.</summary>
    [Fact]
    public void PromptAndResourceOutput_IsSegmented()
    {
        var prompt = JsonNode.Parse("""
            {"description":"About a claim","messages":[
              {"role":"user","content":{"type":"text","text":"Summarize C1"}},
              {"role":"assistant","content":{"type":"resource","resource":{"uri":"x://y","text":"embedded"}}},
              {"role":"user","content":{"type":"image","data":"AAAA","mimeType":"image/png"}}]}
            """)!;
        var resource = JsonNode.Parse("""{"contents":[{"uri":"x://a","text":"hello"},{"uri":"x://b","blob":"AAAA"}]}""")!;

        var promptSegments = ResultSegments.ForPrompt(prompt);
        var resourceSegments = ResultSegments.ForResource(resource);
        promptSegments.Replace(1, "[REDACTED]");

        Assert.Equal(["About a claim", "Summarize C1", "x://y", "embedded"], promptSegments.Segments.Select(s => s.Text));
        Assert.Equal(1, promptSegments.UninspectedItems);
        Assert.Equal("[REDACTED]", prompt["messages"]![0]!["content"]!["text"]!.GetValue<string>());
        Assert.Equal(["x://a", "hello", "x://b"], resourceSegments.Segments.Select(s => s.Text));
        Assert.Equal(1, resourceSegments.UninspectedItems);
    }
}
