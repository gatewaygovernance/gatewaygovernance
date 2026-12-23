using Platform.Security.Manifests;
using Platform.Security.Mcp;

namespace Platform.UnitTests.Security;

/// <summary>
/// The governed URI template subset (simple <c>{name}</c> variables, one segment each) and resource/prompt pinning.
/// </summary>
public sealed class UriTemplateTests
{
    /// <summary>Only simple variables in absolute templates are supported.</summary>
    /// <param name="template">Template.</param>
    /// <param name="supported">Expected outcome.</param>
    [Theory]
    [InlineData("claims://claims/{claimId}", true)]
    [InlineData("https://docs.example/{team}/pages/{page}", true)]
    [InlineData("claims://claims/{+path}", false)]
    [InlineData("claims://claims{/path}", false)]
    [InlineData("claims://claims/{a}{b}", false)]
    [InlineData("claims://claims/{a}/{a}", false)]
    [InlineData("claims://claims/{a", false)]
    [InlineData("claims://claims/fixed", false)]
    [InlineData("/relative/{id}", false)]
    [InlineData("claims://claims?id={id}", false)]
    [InlineData("claims://claims/x#{id}", false)]
    [InlineData("claims://claims/{id}?view=full", true)]
    public void Templates_AreChecked(string template, bool supported) => Assert.Equal(supported, UriTemplates.IsSupported(template, out _));

    /// <summary>Each variable matches exactly one safe segment.</summary>
    /// <param name="uri">Requested URI.</param>
    /// <param name="matches">Expected outcome.</param>
    [Theory]
    [InlineData("claims://claims/C1", true)]
    [InlineData("claims://claims/C1-2024.json", true)]
    [InlineData("claims://claims/", false)]
    [InlineData("claims://claims/C1/history", false)]
    [InlineData("claims://claims/..", false)]
    [InlineData("claims://claims/.", false)]
    [InlineData("claims://claims/%2E%2E", false)]
    [InlineData("claims://claims/a%2fb", false)]
    [InlineData("claims://claims/a%5Cb", false)]
    [InlineData("claims://claims/a\\b", false)]
    [InlineData("claims://claims/C1?all=true", false)]
    [InlineData("claims://claims/C1#x", false)]
    [InlineData("CLAIMS://claims/C1", false)]
    [InlineData("claims://claims/C1~v2", true)]
    [InlineData("claims://claims/C%201", true)]
    [InlineData("claims://claims/C1\n", false)]
    [InlineData("claims://claims/C1&all=true", false)]
    [InlineData("claims://claims/C1=x", false)]
    [InlineData("claims://claims/C1;x", false)]
    [InlineData("claims://claims/C1%252F", false)]
    [InlineData("claims://claims/C1%0A", false)]
    [InlineData("claims://claims/C1%7F", false)]
    [InlineData("claims://claims/C 1", false)]
    public void Uris_MatchOneSafeSegment(string uri, bool matches) => Assert.Equal(matches, UriTemplates.Matches("claims://claims/{claimId}", uri));

    /// <summary>A template registered before query variables were refused never matches.</summary>
    [Fact]
    public void UnsupportedTemplates_NeverMatch() => Assert.False(UriTemplates.Matches("claims://claims?id={id}", "claims://claims?id=C1"));

    /// <summary>Equivalent declarations hash alike; any change a model could read changes the hash.</summary>
    [Fact]
    public void Manifests_NormalizeAndPin()
    {
        var declared = PromptManifestHash.Compute("p", "d", [new PromptArgumentManifest("a", null, false)]);
        var advertised = PromptManifestHash.ComputeAdvertised(System.Text.Json.Nodes.JsonNode.Parse("""{"name":"p","description":"d","arguments":[{"name":"a","required":false,"description":""}]}""")!.AsObject());
        var required = PromptManifestHash.Compute("p", "d", [new PromptArgumentManifest("a", null, true)]);

        Assert.Equal(declared, advertised);
        Assert.NotEqual(declared, required);
        Assert.NotEqual(ResourceManifestHash.Compute("r", "x://a", null, "d", null), ResourceManifestHash.Compute("r", null, "x://a", "d", null));
    }
}
