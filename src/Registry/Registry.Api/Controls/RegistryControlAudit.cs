namespace Registry.Api.Controls;

/// <summary>
/// Tells the caller that a registry control in <c>audit</c> mode let the request through when it would have refused
/// it (ADR-0011 decision 2): the response carries <c>X-Control-Audit: {control}:{reason}</c>, and the finding is logged.
/// </summary>
public static class RegistryControlAudit
{
    /// <summary>Response header listing audit-mode findings.</summary>
    public const string Header = "X-Control-Audit";

    /// <summary>
    /// Records a finding on the current response.
    /// </summary>
    /// <param name="http">Current request, if any.</param>
    /// <param name="controlId">Control id.</param>
    /// <param name="reason">Refusal reason that was not enforced.</param>
    public static void Record(HttpContext? http, string controlId, string reason)
    {
        if (http is null || http.Response.HasStarted) return;
        http.Response.Headers.Append(Header, $"{controlId}:{reason}");
    }
}
