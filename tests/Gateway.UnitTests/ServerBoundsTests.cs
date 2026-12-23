using System.Text.Json.Nodes;
using Gateway.Routing.Backend;
using Gateway.TestSupport;
using Platform.Policy;

namespace Gateway.UnitTests;

/// <summary>
/// MS-F09 (ADR-0013 decision 6): a server's bounds tighten the gateway's limits and never loosen them, and item counts
/// come from the reply's result lists.
/// </summary>
public sealed class ServerBoundsTests
{
    private static readonly BackendOptions Options = new() { RequestTimeout = TimeSpan.FromSeconds(30), MaxResponseBytes = 1_000_000 };

    /// <summary>Lower bounds apply; higher ones are capped at the gateway ceiling.</summary>
    [Fact]
    public void Bounds_OnlyTighten()
    {
        var tighter = ServerBounds.For(TestPolicies.Server() with { Bounds = new ServerBoundsDto(5, 4096, 10) }, Options);
        var looser = ServerBounds.For(TestPolicies.Server() with { Bounds = new ServerBoundsDto(600, 50_000_000, null) }, Options);
        var none = ServerBounds.For(TestPolicies.Server(), Options);

        Assert.Equal(new ServerBounds(TimeSpan.FromSeconds(5), 4096, 10), tighter);
        Assert.Equal(new ServerBounds(TimeSpan.FromSeconds(30), 1_000_000, null), looser);
        Assert.Equal(looser, none);
    }

    /// <summary>The longest result list counts.</summary>
    [Fact]
    public void ItemCount_ReadsResultLists()
    {
        var reply = JsonNode.Parse("""{"jsonrpc":"2.0","id":"1","result":{"content":[{},{},{}],"tools":[{}]}}""")!.AsObject();

        Assert.Equal(3, ServerBounds.ItemCount(reply));
        Assert.Equal(0, ServerBounds.ItemCount(JsonNode.Parse("""{"jsonrpc":"2.0","id":"1","error":{"code":1}}""")!.AsObject()));
    }
}
