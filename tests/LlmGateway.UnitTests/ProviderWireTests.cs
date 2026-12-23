using System.Text.Json;
using System.Text.Json.Nodes;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;
using LlmGateway.Providers.Anthropic;
using LlmGateway.Providers.OpenAi;

namespace LlmGateway.UnitTests;

/// <summary>
/// Upstream wire formats: the internal shape maps to OpenAI-compatible and Anthropic Messages bodies, and answers and
/// stream events map back, with usage.
/// </summary>
public sealed class ProviderWireTests
{
    private static readonly ProviderBinding Binding = new() { Model = "m", Version = "1", Adapter = "x", Endpoint = "https://p.test", UpstreamModel = "vendor-m" };

    private static readonly ChatRequest Request = new(
        "m",
        [
            new ChatMessage(ChatRoles.System, [ContentPart.OfText("Be brief.")]),
            new ChatMessage(ChatRoles.User, [ContentPart.OfText("Look up claim C-1.")]),
            new ChatMessage(ChatRoles.Assistant, [], [new ToolCall("call-1", "claims_lookup", "{\"id\":\"C-1\"}")]),
            new ChatMessage(ChatRoles.Tool, [ContentPart.OfText("Paid.")], ToolCallId: "call-1"),
        ],
        [new ToolDefinition("claims_lookup", "Looks up a claim.", JsonDocument.Parse("{\"type\":\"object\"}").RootElement)],
        null,
        new SamplingParameters(Temperature: 0.2, Stop: ["END"]),
        256,
        false);

    /// <summary>The OpenAI body names the upstream model and keeps roles, tool calls and limits; streams ask for usage.</summary>
    [Fact]
    public void OpenAi_BodyCarriesTheInternalShape()
    {
        var body = OpenAiWire.ChatBody(Binding, Request, stream: true);

        Assert.Equal(("vendor-m", 256, 4), (body["model"]!.GetValue<string>(), body["max_tokens"]!.GetValue<int>(), body["messages"]!.AsArray().Count));
        Assert.Equal("claims_lookup", body["messages"]![2]!["tool_calls"]![0]!["function"]!["name"]!.GetValue<string>());
        Assert.Equal("call-1", body["messages"]![3]!["tool_call_id"]!.GetValue<string>());
        Assert.True(body["stream_options"]!["include_usage"]!.GetValue<bool>());
    }

    /// <summary>The Anthropic body lifts the system message, maps tool calls and results to blocks, and requires an output limit.</summary>
    [Fact]
    public void Anthropic_BodyMapsSystemAndTools()
    {
        var body = AnthropicWire.Body(Binding, Request, stream: false);

        Assert.Equal(("Be brief.", 256, 3), (body["system"]!.GetValue<string>(), body["max_tokens"]!.GetValue<int>(), body["messages"]!.AsArray().Count));
        Assert.Equal("tool_use", body["messages"]![1]!["content"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("C-1", body["messages"]![1]!["content"]![0]!["input"]!["id"]!.GetValue<string>());
        Assert.Equal(("user", "tool_result", "call-1"), (body["messages"]![2]!["role"]!.GetValue<string>(), body["messages"]![2]!["content"]![0]!["type"]!.GetValue<string>(), body["messages"]![2]!["content"]![0]!["tool_use_id"]!.GetValue<string>()));
        Assert.Equal("END", body["stop_sequences"]![0]!.GetValue<string>());
    }

    /// <summary>An Anthropic answer maps text, tool use, the finish reason and usage including cache reads.</summary>
    [Fact]
    public void Anthropic_MessageMapsBack()
    {
        var completion = AnthropicWire.ParseMessage(JsonNode.Parse("""
            {"model":"vendor-m","stop_reason":"tool_use",
             "content":[{"type":"text","text":"Checking."},{"type":"tool_use","id":"t1","name":"claims_lookup","input":{"id":"C-2"}}],
             "usage":{"input_tokens":10,"cache_read_input_tokens":5,"output_tokens":3}}
            """)!, Binding);

        var choice = Assert.Single(completion.Choices);
        Assert.Equal(("Checking.", "tool_calls", "claims_lookup"), (choice.Message.Text, choice.FinishReason, choice.Message.ToolCalls![0].Name));
        Assert.Equal(new TokenUsage(15, 3, 5), completion.Usage);
    }

    /// <summary>Anthropic stream events become text, tool-call fragments, the finish reason and final usage.</summary>
    [Fact]
    public void Anthropic_StreamMapsBack()
    {
        var state = new AnthropicWire.StreamState();
        string[] events =
        [
            """{"type":"message_start","message":{"model":"vendor-m","usage":{"input_tokens":9,"output_tokens":1}}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hi"}}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"t1","name":"lookup"}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"id\":1}"}}""",
            """{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":4}}""",
            """{"type":"message_stop"}""",
        ];

        var parsed = events.SelectMany(e => state.Parse(JsonNode.Parse(e))).ToList();

        Assert.True(state.Done);
        Assert.Equal("Hi", parsed[0].Text);
        Assert.Equal(("t1", "lookup"), (parsed[1].ToolCall!.Id, parsed[1].ToolCall!.Name));
        Assert.Equal("{\"id\":1}", parsed[2].ToolCall!.Arguments);
        Assert.Equal("stop", parsed[3].FinishReason);
        Assert.Equal(new TokenUsage(9, 4), parsed[4].Usage);
    }
}
