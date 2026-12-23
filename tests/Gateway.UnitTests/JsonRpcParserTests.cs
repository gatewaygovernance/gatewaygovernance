using Gateway.Core.JsonRpc;

namespace Gateway.UnitTests;

/// <summary>
/// Strict JSON-RPC parsing.
/// </summary>
public sealed class JsonRpcParserTests
{
    /// <summary>A valid request parses with id, method and params.</summary>
    [Fact]
    public void Request_Parses()
    {
        var parsed = JsonRpcParser.Parse("""{"jsonrpc":"2.0","id":"a1","method":"tools/call","params":{"name":"x"}}""");

        Assert.Null(parsed.Error);
        Assert.Equal("tools/call", parsed.Request!.Method);
        Assert.Equal("a1", parsed.Request.Id!.ToString());
        Assert.False(parsed.Request.IsNotification);
    }

    /// <summary>Messages without id are notifications.</summary>
    [Fact]
    public void Notification_HasNoId() =>
        Assert.True(JsonRpcParser.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}""").Request!.IsNotification);

    /// <summary>Client responses are recognised (and later dropped).</summary>
    [Fact]
    public void ClientResponse_IsRecognised() =>
        Assert.True(JsonRpcParser.Parse("""{"jsonrpc":"2.0","id":1,"result":{}}""").IsClientResponse);

    /// <summary>Invalid shapes produce the right JSON-RPC error codes.</summary>
    [Theory]
    [InlineData("""[{"jsonrpc":"2.0","id":1,"method":"ping"}]""", JsonRpcConstants.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", JsonRpcConstants.InvalidRequest)]
    [InlineData("""{"id":1,"method":"ping"}""", JsonRpcConstants.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":{"x":1},"method":"ping"}""", JsonRpcConstants.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"ping","params":[1]}""", JsonRpcConstants.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0",""", JsonRpcConstants.ParseError)]
    public void InvalidMessages_AreRejected(string body, int expectedCode) =>
        Assert.Equal(expectedCode, JsonRpcParser.Parse(body).Error!.Error!.Code);

    /// <summary>Deeply nested JSON is rejected (resource exhaustion guard).</summary>
    [Fact]
    public void ExcessiveNesting_IsRejected()
    {
        var nested = new string('[', 100) + new string(']', 100);

        var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"x\",\"params\":{\"a\":" + nested + "}}";

        Assert.Equal(JsonRpcConstants.ParseError, JsonRpcParser.Parse(body).Error!.Error!.Code);
    }
}
