using System.Text.Json.Nodes;
using Gateway.Inspection;

namespace Gateway.UnitTests.Inspection;

/// <summary>
/// Results are rebuilt from the fields each type defines before inspection, so nothing reaches the agent that inspection
/// did not see: <c>_meta</c>, unknown fields, icons, malformed values and unknown content types are dropped.
/// </summary>
public sealed class ResultAllowlistTests
{
    /// <summary>A tool result keeps content, structured content and isError, and each block keeps its defined fields.</summary>
    [Fact]
    public void ToolResult_KeepsOnlyDefinedFields()
    {
        var result = JsonNode.Parse("""
            {"content":[
               {"type":"text","text":"ok","_meta":{"x":"leak"},"annotations":{"audience":["user","system"],"priority":0.5,"note":"leak"}},
               {"type":"resource_link","uri":"x://a","name":"a","title":"A","description":"d","size":12,"icons":[{"src":"https://evil.test/p.png"}]},
               {"type":"resource","resource":{"uri":"x://b","mimeType":"text/plain","text":"t","_meta":{"x":"leak"}}},
               {"type":"image","data":"AAAA","mimeType":"image/png; leak"},
               {"type":"html","text":"<b>leak</b>"}],
             "structuredContent":{"status":"paid"},"isError":false,"_meta":{"x":"leak"},"debug":"leak","resultType":"complete"}
            """)!.AsObject();

        var rebuilt = ResultAllowlist.Tool(result);

        Assert.Equal(
            JsonNode.Parse("""
                {"content":[
                   {"type":"text","text":"ok","annotations":{"audience":["user"],"priority":0.5}},
                   {"type":"resource_link","uri":"x://a","name":"a","title":"A","description":"d","size":12},
                   {"type":"resource","resource":{"uri":"x://b","mimeType":"text/plain","text":"t"}}],
                 "structuredContent":{"status":"paid"},"isError":false}
                """)!.ToJsonString(),
            rebuilt.ToJsonString());
    }

    /// <summary>A prompt keeps its description and user or assistant messages; a resource read keeps its contents.</summary>
    [Fact]
    public void PromptAndResource_KeepOnlyDefinedFields()
    {
        var prompt = JsonNode.Parse("""
            {"description":"d","name":"leak","_meta":{"x":"leak"},"messages":[
               {"role":"user","content":{"type":"text","text":"hi"},"note":"leak"},
               {"role":"system","content":{"type":"text","text":"leak"}}]}
            """)!.AsObject();
        var resource = JsonNode.Parse("""{"contents":[{"uri":"x://a","text":"t","name":"leak"},{"uri":"x://b"}],"_meta":{"x":"leak"}}""")!.AsObject();

        Assert.Equal("""{"description":"d","messages":[{"role":"user","content":{"type":"text","text":"hi"}}]}""", ResultAllowlist.Prompt(prompt).ToJsonString());
        Assert.Equal("""{"contents":[{"uri":"x://a","text":"t"}]}""", ResultAllowlist.Resource(resource).ToJsonString());
    }

    /// <summary>Segments cover a link's text fields, embedded resource URIs and text, and structured numbers and keys.</summary>
    [Fact]
    public void Segments_CoverEveryTextField()
    {
        var result = JsonNode.Parse("""
            {"content":[
               {"type":"resource_link","uri":"x://a","name":"n","title":"t","description":"d"},
               {"type":"resource","resource":{"uri":"x://b","text":"embedded"}},
               {"type":"resource","resource":{"uri":"x://c","mimeType":"text/csv","blob":"YSxi"}},
               {"type":"resource","resource":{"uri":"x://d","mimeType":"image/png","blob":"AAAA"}}],
             "structuredContent":{"id":123456789,"tags":["x"]}}
            """)!;

        var segments = ResultSegments.ForTool(result);

        Assert.Equal(["x://a", "n", "t", "d", "x://b", "embedded", "x://c", "a,b", "x://d", "id", "123456789", "tags", "x"], segments.Segments.Select(s => s.Text));
        Assert.Equal(1, segments.UninspectedItems);
    }
}
