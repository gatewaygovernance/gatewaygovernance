namespace Platform.Security.Authentication;

/// <summary>
/// Keeps an admin plane's authentication off the data plane. A gateway registers one ASP.NET authentication scheme,
/// its admin JWT, and ASP.NET makes a lone scheme the default, so the authentication middleware would validate every
/// agent request against the admin issuer: wasted work, and a dependency of agent traffic on the admin IdP (an
/// unreachable admin IdP slowed every call). With the default suppressed, admin endpoints still authenticate through
/// their authorization policy's scheme, and data-plane requests are authenticated only by the gateway's own pipeline.
/// </summary>
public static class AdminSchemes
{
    /// <summary>The ASP.NET switch that stops a lone scheme from becoming the default.</summary>
    public const string SuppressAutoDefaultSchemeSwitch = "Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme";

    /// <summary>
    /// Suppresses the automatic default scheme for this process.
    /// </summary>
    public static void KeepOffTheDataPlane() => AppContext.SetSwitch(SuppressAutoDefaultSchemeSwitch, true);
}
