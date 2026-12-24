using System.Globalization;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Policy.Authorization;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Identity.Replay;
using Platform.Identity.Sessions;
using Platform.Policy.Client;

namespace Gateway.Policy.Approval;

/// <summary>
/// Settings of write-approval in the controls file.
/// </summary>
public sealed class WriteApprovalSettings
{
    /// <summary>Oldest approval token accepted, in seconds since it was issued (30-900).</summary>
    public int MaxAgeSeconds { get; set; } = 300;
}

/// <summary>
/// write-approval: when the agent's tier requires it, a call to a tool that writes (or does not declare that it only reads)
/// needs the person's approval of that exact call (<see cref="ToolCallApproval"/>). The approval token must come from a
/// trusted subject issuer, name the same person as the subject token, be recent, cover this server, tool and argument
/// digest, and is accepted once. A refusal lists the authorization details the client must obtain.
/// </summary>
/// <param name="providers">Identity providers.</param>
/// <param name="replay">Replay guard (approvals are single use).</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="options">Gateway options (environment).</param>
/// <param name="clock">Time source.</param>
public sealed class WriteApprovalStage(IdentityProviderRegistry providers, TokenReplayGuard replay, IControls controls, IOptions<GatewayOptions> options, TimeProvider clock) : IGatewayStage
{
    /// <inheritdoc />
    public int Order => StageOrder.Policy + 60;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        if (context.Request.Method != ToolAuthorizationStage.ToolsCall || context.RequiredPolicy.TierRequirements?.RequireHumanApprovalForWrites != true) return await next(context);

        var tool = ToolAuthorizationStage.RequiredTool(context);
        if (tool.Tool.Writes == false) return await next(context);

        var now = clock.GetUtcNow();
        var mode = controls.ModeFor(GatewayControls.WriteApproval, context.RequiredPolicy, now);
        if (mode == ControlMode.Off) return await next(context);

        var required = ToolCallApproval.Required(tool.Server.Key, tool.ExposedName, context.Request.Params?["arguments"]);
        var problem = await CheckAsync(context, required, now);
        if (problem is null) return await next(context);

        if (mode == ControlMode.Audit)
        {
            ControlAudit.Record(context, GatewayControls.WriteApproval, GatewayReasons.HumanApprovalRequired);
            return await next(context);
        }

        throw new GatewayRejection(403, GatewayErrorCodes.Forbidden, GatewayReasons.HumanApprovalRequired, $"This tool writes and needs the person's approval: {problem}.")
        {
            ErrorData = new JsonObject { ["authorizationDetails"] = new JsonArray(required) },
        };
    }

    /// <summary>
    /// Validates the approval token against the call, consuming it when it is good.
    /// </summary>
    /// <returns>What is wrong, or <c>null</c> when the call is approved.</returns>
    private async Task<string?> CheckAsync(GatewayContext context, JsonObject required, DateTimeOffset now)
    {
        var token = context.Http.Request.Headers[ToolCallApproval.Header].ToString();
        if (string.IsNullOrWhiteSpace(token)) return "no approval token was presented";
        if (context.Subject is not { } subject) return "the call has no subject to approve it";

        ValidatedIdentity approval;
        try
        {
            approval = await providers.ValidateAsync(token, new TokenValidationContext(TokenRole.Subject, options.Value.Environment), context.Http.RequestAborted);
        }
        catch (IdentityRejection)
        {
            return "the approval token is not valid";
        }

        if (approval.Issuer != subject.Issuer || approval.Subject != subject.Subject) return "the approval token names another person";
        var maxAge = TimeSpan.FromSeconds(Math.Clamp(controls.SettingsFor<WriteApprovalSettings>(GatewayControls.WriteApproval)?.MaxAgeSeconds ?? new WriteApprovalSettings().MaxAgeSeconds, 30, 900));
        if (IssuedAt(approval) is not { } issued || now - issued > maxAge) return "the approval token is too old";
        if (!ToolCallApproval.Covers(approval, required)) return "the approval token does not cover this tool and these arguments";

        try
        {
            await replay.ConsumeAsync(approval, context.Http.RequestAborted);
        }
        catch (IdentityRejection)
        {
            return "the approval token has already been used";
        }

        return null;
    }

    /// <summary>
    /// When the approval token was issued.
    /// </summary>
    private static DateTimeOffset? IssuedAt(ValidatedIdentity approval) =>
        approval.Claims.GetValueOrDefault(SessionLimit.IssuedAtClaim) is string text && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
}
