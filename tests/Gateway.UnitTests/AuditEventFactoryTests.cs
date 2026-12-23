using System.Text.Json;
using System.Text.Json.Nodes;
using Gateway.Audit;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Platform.Audit;
using Platform.Audit.Transports;

namespace Gateway.UnitTests;

/// <summary>
/// The audit event bounds what a caller or server controls (security audit 2026-11): the audit stage runs before
/// identity, so an unauthenticated request must not be able to write an event too large for the audit pipeline, or a
/// new metric series per request.
/// </summary>
public sealed class AuditEventFactoryTests
{
    /// <summary>A registered method is recorded as sent.</summary>
    [Fact]
    public void RegisteredMethod_IsRecorded()
    {
        Assert.Equal("tools/call", Create("tools/call").Method);
    }

    /// <summary>An unregistered or oversized method, however long, is recorded as unknown.</summary>
    [Theory]
    [InlineData("tools/explode")]
    [InlineData("<script>")]
    [InlineData("")]
    public void UnregisteredMethod_IsUnknown(string method)
    {
        Assert.Equal(AuditMethodName.Unknown, Create(method).Method);
    }

    /// <summary>A one-megabyte method name yields a small event.</summary>
    [Fact]
    public void HugeMethod_YieldsASmallEvent()
    {
        var auditEvent = Create(new string('<', 1_000_000));

        Assert.Equal(AuditMethodName.Unknown, auditEvent.Method);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(auditEvent, AuditJson.Options).Length < 4096);
    }

    /// <summary>A long reason (a backend server's refusal) is cut.</summary>
    [Fact]
    public void LongReason_IsCut()
    {
        var auditEvent = Create("tools/call", new string('r', 100_000));

        Assert.Equal(GatewayAuditEventFactory.MaxReasonLength, auditEvent.Reason!.Length);
    }

    /// <summary>
    /// Creates the event for a request with a method and a reason.
    /// </summary>
    private static AuditEvent Create(string method, string? reason = null)
    {
        var factory = new GatewayAuditEventFactory(Options.Create(new Gateway.Core.GatewayOptions()), new ManualClock(), new AuditMethodName([new Handler("tools/call")]));
        var context = new GatewayContext(new DefaultHttpContext(), new JsonRpcRequest(JsonValue.Create(1), method, null), "trace-1");
        return factory.Create(context, AuditDecisions.Deny, reason, TimeSpan.Zero);
    }

    /// <summary>
    /// A registered method handler that is never invoked.
    /// </summary>
    /// <param name="method">Method name.</param>
    private sealed class Handler(string method) : IMcpMethodHandler
    {
        /// <inheritdoc />
        public string Method => method;

        /// <inheritdoc />
        public Task<JsonRpcResponse?> HandleAsync(GatewayContext context) => throw new NotSupportedException();
    }
}
