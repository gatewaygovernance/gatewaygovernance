using System.Text.Json.Nodes;
using Platform.Security.Mcp;

namespace Platform.UnitTests.Security;

/// <summary>
/// MCP 2026-07-28 header mirroring: value encoding (the specification's examples) and the <c>x-mcp-header</c>
/// annotation rules.
/// </summary>
public sealed class McpHeaderTests
{
    /// <summary>Values are encoded exactly as the specification's examples show, and decode back.</summary>
    /// <param name="value">Original value.</param>
    /// <param name="header">Expected header value.</param>
    [Theory]
    [InlineData("us-west1", "us-west1")]
    [InlineData("Hello, 世界", "=?base64?SGVsbG8sIOS4lueVjA==?=")]
    [InlineData(" padded ", "=?base64?IHBhZGRlZCA=?=")]
    [InlineData("line1\nline2", "=?base64?bGluZTEKbGluZTI=?=")]
    [InlineData("=?base64?literal?=", "=?base64?PT9iYXNlNjQ/bGl0ZXJhbD89?=")]
    public void Values_RoundTrip(string value, string header)
    {
        Assert.Equal(header, McpHeaderValues.Encode(value));
        Assert.True(McpHeaderValues.TryDecode(header, out var decoded));
        Assert.Equal(value, decoded);
    }

    /// <summary>Received values with control characters or a broken sentinel are refused.</summary>
    /// <param name="header">Header value.</param>
    [Theory]
    [InlineData("a\rb")]
    [InlineData("=?base64?not base64!?=")]
    [InlineData("=?base64?/w==?=")]
    public void MalformedValues_AreRefused(string header) => Assert.False(McpHeaderValues.TryDecode(header, out _));

    /// <summary>Primitives are rendered as the specification requires; other values are not mirrored.</summary>
    [Fact]
    public void Primitives_AreRendered()
    {
        Assert.Equal("42", McpHeaderValues.ToHeaderString(JsonValue.Create(42)));
        Assert.Equal("-7", McpHeaderValues.ToHeaderString(JsonNode.Parse("-7")));
        Assert.Equal("true", McpHeaderValues.ToHeaderString(JsonValue.Create(true)));
        Assert.Equal("x", McpHeaderValues.ToHeaderString(JsonValue.Create("x")));
        Assert.Null(McpHeaderValues.ToHeaderString(JsonNode.Parse("1.5")));
        Assert.Null(McpHeaderValues.ToHeaderString(new JsonObject()));
    }

    /// <summary>Annotations on properties reached through <c>properties</c> only are read with their paths and values.</summary>
    [Fact]
    public void ValidAnnotations_AreRead()
    {
        var schema = JsonNode.Parse("""
            {"type":"object","properties":{
              "region":{"type":"string","x-mcp-header":"Region"},
              "target":{"type":"object","properties":{"tenant":{"type":"integer","x-mcp-header":"Tenant"}}}}}
            """);

        var headers = McpParamHeaderAnnotations.Read(schema, out var errors);

        Assert.Empty(errors);
        Assert.Equal(["Mcp-Param-Region", "Mcp-Param-Tenant"], headers.Select(h => h.HeaderName));
        var arguments = JsonNode.Parse("""{"region":"us-west1","target":{"tenant":12}}""");
        Assert.Equal(["us-west1", "12"], headers.Select(h => h.ValueIn(arguments)));
        Assert.Null(headers[0].ValueIn(JsonNode.Parse("""{"region":null}""")));
    }

    /// <summary>Every rule violation is reported (and no annotation is returned).</summary>
    /// <param name="schema">Input schema.</param>
    [Theory]
    [InlineData("""{"type":"object","properties":{"a":{"type":"number","x-mcp-header":"A"}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":""}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"Bad Name"}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"X"},"b":{"type":"string","x-mcp-header":"x"}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"array","items":{"type":"string","x-mcp-header":"Item"}}}}""")]
    [InlineData("""{"type":"object","anyOf":[{"properties":{"a":{"type":"string","x-mcp-header":"A"}}}]}""")]
    [InlineData("""{"type":"object","$defs":{"d":{"type":"string","x-mcp-header":"D"}}}""")]
    [InlineData("""{"type":"string","x-mcp-header":"Root"}""")]
    public void InvalidAnnotations_AreReported(string schema)
    {
        var headers = McpParamHeaderAnnotations.Read(JsonNode.Parse(schema), out var errors);

        Assert.NotEmpty(errors);
        Assert.Empty(headers);
    }
}
