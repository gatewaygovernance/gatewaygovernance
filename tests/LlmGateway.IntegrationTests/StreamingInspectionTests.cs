using System.Text.Json.Nodes;
using LlmGateway.IntegrationTests.Infrastructure;
using LlmGateway.Pipeline.Inspection;
using Microsoft.Extensions.DependencyInjection;
using Platform.Guardrail.Contract;

namespace LlmGateway.IntegrationTests;

/// <summary>
/// Streamed completions (ADR-0017 decision 7): each inspection reads already-released text before the held window, so
/// a label released earlier still marks the value it precedes; text is released in half-window steps; and streamed
/// tool-call arguments are inspected decoded.
/// </summary>
public sealed class StreamingInspectionTests
{
    private const string Key = "mcpk_stream_0123456789";

    /// <summary>A labelled identifier streamed in small chunks is redacted, though its label is released before its value is inspected.</summary>
    /// <param name="chunkSize">Characters per streamed delta.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task LabelledValues_AreRedactedAcrossChunks(int chunkSize)
    {
        using var gateway = Gateway(out var client);
        gateway.Models.Reply = Filler(700) + "Member ID: XJ1234567 is active. " + Filler(700);
        gateway.Models.ChunkSize = chunkSize;

        var (text, finish, _, error) = LlmTestAgents.ReadStream(await (await client.SendAsync("/v1/chat/completions", Key, Streamed())).Content.ReadAsStringAsync());

        Assert.Null(error);
        Assert.Equal("stop", finish);
        Assert.Contains("Member ID: [REDACTED:member-id] is active.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("XJ1234567", text, StringComparison.Ordinal);
    }

    /// <summary>The guardrail runs once per half window released, not once per streamed chunk.</summary>
    [Fact]
    public async Task Streams_AreInspectedInHalfWindowSteps()
    {
        var counter = new CompletionCalls();
        using var gateway = Gateway(out var client, services => services.AddSingleton<IGuardrailClient>(p => new CountingGuardrail(p.GetRequiredService<LibraryGuardrail>(), counter)));
        var reply = Filler(4000);
        gateway.Models.Reply = reply;
        gateway.Models.ChunkSize = 2;

        var (text, _, _, error) = LlmTestAgents.ReadStream(await (await client.SendAsync("/v1/chat/completions", Key, Streamed())).Content.ReadAsStringAsync());

        Assert.Null(error);
        Assert.Equal(reply, text);
        Assert.InRange(counter.Count, 1, (reply.Length / (new StreamingInspectionSettings().WindowChars / 2)) + 2);
    }

    /// <summary>Streamed tool-call arguments are inspected decoded, so a <c>\u</c> escape does not hide a card number.</summary>
    [Fact]
    public async Task StreamedToolCallArguments_AreInspectedDecoded()
    {
        using var gateway = Gateway(out var client);
        gateway.Models.Reply = "Looking it up.";
        gateway.Models.ToolCallArguments = "{\"card\":\"\\u0034111 1111 1111 1111\"}";

        var events = await (await client.SendAsync("/v1/chat/completions", Key, Streamed())).Content.ReadAsStringAsync();

        var call = LlmTestAgents.StreamChunks(events).SelectMany(c => c["choices"]?.AsArray() ?? []).Select(c => c?["delta"]?["tool_calls"]?[0]).Single(c => c is not null)!;
        Assert.Equal(("lookup", "{\"card\":\"[REDACTED:pan]\"}"), (call["function"]!["name"]!.GetValue<string>(), call["function"]!["arguments"]!.GetValue<string>()));
    }

    /// <summary>
    /// Text with no sensitive data, of a given length.
    /// </summary>
    private static string Filler(int length) => string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet. ", (length / 28) + 1))[..length];

    /// <summary>
    /// A streamed chat body.
    /// </summary>
    private static JsonObject Streamed()
    {
        var body = LlmTestAgents.Chat();
        body["stream"] = true;
        return body;
    }

    /// <summary>
    /// A gateway with one registered agent.
    /// </summary>
    private static LlmGatewayFactory Gateway(out HttpClient client, Action<IServiceCollection>? services = null)
    {
        var gateway = new LlmGatewayFactory(configureServices: services);
        gateway.Registry.Register(LlmTestAgents.Agent($"spn-stream-{Guid.NewGuid():N}"), [LlmTestAgents.ChatModel], Key);
        client = gateway.CreateClient();
        return gateway;
    }

    /// <summary>
    /// Counts completion-hook guardrail calls.
    /// </summary>
    private sealed class CompletionCalls
    {
        private int _count;

        /// <summary>Calls counted.</summary>
        public int Count => _count;

        /// <summary>Counts a call.</summary>
        public void Add() => Interlocked.Increment(ref _count);
    }

    /// <summary>
    /// A guardrail that counts completion-hook calls and passes them on.
    /// </summary>
    /// <param name="inner">Guardrail.</param>
    /// <param name="calls">Counter.</param>
    private sealed class CountingGuardrail(IGuardrailClient inner, CompletionCalls calls) : IGuardrailClient
    {
        /// <inheritdoc />
        public Task<GuardrailVerdictV1> InspectAsync(GuardrailRequestV1 request, CancellationToken cancellationToken)
        {
            if (request.Context?.Hook == InspectionHooks.Completion) calls.Add();
            return inner.InspectAsync(request, cancellationToken);
        }
    }
}
