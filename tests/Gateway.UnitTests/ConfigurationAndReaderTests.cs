using System.Text;
using Gateway.Core;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Sessions;
using Gateway.Routing.Backend;
using Gateway.TestSupport;
using Gateway.Transport;
using Gateway.Transport.Handlers;
using Gateway.Transport.Pipeline;
using Gateway.Transport.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Platform.Identity;

namespace Gateway.UnitTests;

/// <summary>
/// Secure-by-default backend configuration, SSE response reading and session lifetimes.
/// </summary>
public sealed class ConfigurationAndReaderTests
{
    /// <summary>With backend-mtls enforced (the default) the backend cannot start without a certificate.</summary>
    [Fact]
    public void Backend_RequiresCertificateWhenMutualTlsIsEnforced()
    {
        Assert.Throws<InvalidOperationException>(() => new BackendOptions().Validate(requireMutualTls: true));
        new BackendOptions().Validate(requireMutualTls: false);
    }

    /// <summary>The SSE reader skips notifications and returns the matching response.</summary>
    [Fact]
    public async Task SseReader_ReturnsMatchingResponse()
    {
        const string stream = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}\n\n" +
                              "data: {\"jsonrpc\":\"2.0\",\"id\":\"other\",\"result\":{}}\n\n" +
                              "data: {\"jsonrpc\":\"2.0\",\"id\":\"abc\",\"result\":{\"ok\":true}}\n\n";

        var message = await SseResponseReader.ReadResponseAsync(new MemoryStream(Encoding.UTF8.GetBytes(stream)), "abc", 1_000_000, CancellationToken.None);

        Assert.True(message!["result"]!["ok"]!.GetValue<bool>());
    }

    /// <summary>The SSE reader enforces its size limit.</summary>
    [Fact]
    public async Task SseReader_EnforcesSizeLimit() =>
        await Assert.ThrowsAsync<ResponseTooLargeException>(() => SseResponseReader.ReadResponseAsync(
            new MemoryStream(Encoding.UTF8.GetBytes("data: " + new string('x', 5000) + "\n\n")), "abc", 1000, CancellationToken.None));

    /// <summary>An overlong line is refused as soon as the limit is passed, not after the whole line is buffered.</summary>
    [Fact]
    public async Task SseReader_RefusesAnOverlongLineWhileReadingIt()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("data: " + new string('x', 4_000_000)));

        await Assert.ThrowsAsync<ResponseTooLargeException>(() => SseResponseReader.ReadResponseAsync(stream, "abc", 1000, CancellationToken.None));

        Assert.True(stream.Position < 64 * 1024, $"{stream.Position} bytes were read before the refusal.");
    }

    /// <summary>Lines may end in CRLF, CR or LF, and an event split across reads is still found.</summary>
    [Fact]
    public async Task SseReader_AcceptsEveryLineEnding()
    {
        const string events = "data: {\"jsonrpc\":\"2.0\",\"method\":\"x\"}\r\n\r\ndata: {\"jsonrpc\":\"2.0\",\r\ndata: \"id\":\"abc\",\"result\":{\"ok\":true}}\r\r";

        var message = await SseResponseReader.ReadResponseAsync(new MemoryStream(Encoding.UTF8.GetBytes(events)), "abc", 1_000_000, CancellationToken.None);

        Assert.True(message!["result"]!["ok"]!.GetValue<bool>());
    }

    /// <summary>The request that terminates a session does not save it back when it would otherwise touch it.</summary>
    [Fact]
    public async Task SessionStage_DoesNotResaveATerminatedSession()
    {
        var options = Options.Create(new GatewayOptions { Environment = "prod" });
        var clock = new ManualClock();
        var store = new InMemorySessionStore(options, clock);
        var id = SessionIds.Create();
        var now = clock.GetUtcNow();
        await store.SaveAsync(
            new GatewaySession { IdHash = SessionIds.Hash(id), ActorPrincipal = "spn", ActorIssuer = "https://agents.test", Environment = "prod", ProtocolVersion = "2025-11-25", CreatedAt = now, LastSeenAt = now },
            CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(2));
        var http = new DefaultHttpContext();
        http.Request.Headers[McpHeaders.SessionId] = id;
        http.Request.Headers[McpHeaders.ProtocolVersion] = "2025-11-25";
        var context = new GatewayContext(http, new JsonRpcRequest(null, SessionTerminateHandler.MethodName, null), "trace-1")
        {
            Actor = new ValidatedIdentity("agents", TokenRole.Actor, "spn", "https://agents.test", new Dictionary<string, object>(), now.AddMinutes(5), null),
        };
        var terminate = new SessionTerminateHandler(store);

        await new SessionStage(store, new McpMethodRegistry([terminate]), options, clock).InvokeAsync(context, terminate.HandleAsync);

        Assert.Null(await store.FindAsync(SessionIds.Hash(id), CancellationToken.None));
    }

    /// <summary>Sessions expire on idle and on absolute lifetime.</summary>
    [Fact]
    public void Sessions_ExpireOnIdleAndAbsoluteLifetime()
    {
        var options = new GatewayOptions { SessionIdleTimeout = TimeSpan.FromMinutes(30), SessionMaxLifetime = TimeSpan.FromHours(8) };
        var start = DateTimeOffset.UtcNow;
        var session = new GatewaySession { CreatedAt = start, LastSeenAt = start };

        Assert.True(SessionLifetime.IsAlive(session, options, start.AddMinutes(29)));
        Assert.False(SessionLifetime.IsAlive(session, options, start.AddMinutes(31)));
        session.LastSeenAt = start.AddHours(8);
        Assert.False(SessionLifetime.IsAlive(session, options, start.AddHours(8).AddMinutes(1)));
    }

    /// <summary>Session ids are long, URL-safe and unique; only their hash is stored.</summary>
    [Fact]
    public void SessionIds_AreRandomAndHashed()
    {
        var a = SessionIds.Create();
        var b = SessionIds.Create();

        Assert.NotEqual(a, b);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", a);
        Assert.Matches("^[0-9a-f]{64}$", SessionIds.Hash(a));
        Assert.NotEqual(a, SessionIds.Hash(a));
    }
}
