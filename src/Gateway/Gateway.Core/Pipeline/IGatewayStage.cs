using Gateway.Core.JsonRpc;

namespace Gateway.Core.Pipeline;

/// <summary>
/// The next step in the gateway pipeline.
/// </summary>
/// <param name="context">Request context.</param>
/// <returns>The JSON-RPC response (or <c>null</c> for notifications).</returns>
public delegate Task<JsonRpcResponse?> GatewayDelegate(GatewayContext context);

/// <summary>
/// One layer of the gateway pipeline (identity, session, policy, rate limiting, routing, inspection, audit).
/// A stage may short-circuit by throwing <see cref="Errors.GatewayRejection"/>, act on the request before calling
/// <c>next</c>, or act on the response after it (response-path inspection).
/// </summary>
public interface IGatewayStage
{
    /// <summary>
    /// Execution order; lower runs first (outermost).
    /// </summary>
    int Order { get; }

    /// <summary>
    /// Runs the stage.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <returns>The response.</returns>
    Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next);
}

/// <summary>
/// Well-known stage orders. Gaps leave room for stages added by later phases.
/// </summary>
public static class StageOrder
{
    /// <summary>Audit: outermost, so every outcome (including rejections) is recorded.</summary>
    public const int Audit = 100;

    /// <summary>Protocol: era detection and validation of modern per-request metadata and mirrored headers.</summary>
    public const int Protocol = 150;

    /// <summary>Identity: dual-token validation.</summary>
    public const int Identity = 200;

    /// <summary>Session binding (legacy revisions).</summary>
    public const int Session = 300;

    /// <summary>Enforcement level (deny / suspend / throttle) and policy resolution.</summary>
    public const int Policy = 400;

    /// <summary>Rate limiting.</summary>
    public const int RateLimiting = 500;

    /// <summary>Response-path inspection (wraps routing).</summary>
    public const int Inspection = 600;

    /// <summary>Schema validation.</summary>
    public const int SchemaValidation = 700;
}
