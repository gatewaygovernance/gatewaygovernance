using Microsoft.Extensions.DependencyInjection;
using Platform.Controls.Model;
using Platform.Controls.Reporting;

namespace Platform.Controls.Hosting;

/// <summary>
/// <c>--validate-controls [path]</c>: validates a controls file with the component's own image and exits, so the
/// pipeline check and the running service cannot drift apart (ADR-0011 decision 8). The path is a file or a directory
/// holding <c>{component}.yaml</c>; without one, the configured <c>Controls:File</c> is checked.
/// With <c>--confirm-exceptions</c>, every exception the file cites must also be confirmed as approved by the
/// component's exception verifiers (the AI Registry), so a deploy that relies on an unapproved exception fails in the
/// pipeline instead of silently running the control at its stricter mode.
/// </summary>
public static class ControlsCommand
{
    /// <summary>The command-line switch.</summary>
    public const string Switch = "--validate-controls";

    /// <summary>Optional switch requiring cited exceptions to be confirmed.</summary>
    public const string ConfirmSwitch = "--confirm-exceptions";

    /// <summary>How long confirmation may take.</summary>
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Returns whether the switch is present.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns><c>true</c> when the process should validate and exit.</returns>
    public static bool IsRequested(IReadOnlyList<string> args) => args.Contains(Switch, StringComparer.Ordinal);

    /// <summary>
    /// Validates and writes every error and warning, then confirms cited exceptions when asked.
    /// </summary>
    /// <param name="services">The built service provider (nothing is started).</param>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="output">Where results are written.</param>
    /// <returns>0 when valid (and, if asked, every exception confirmed), 1 when not.</returns>
    public static int Run(IServiceProvider services, IReadOnlyList<string> args, TextWriter output)
    {
        var index = args.ToList().IndexOf(Switch);
        var path = index + 1 < args.Count && !args[index + 1].StartsWith("--", StringComparison.Ordinal) ? args[index + 1] : null;
        var component = services.GetRequiredService<ControlsComponent>().Name;
        var result = services.GetRequiredService<ControlsLoader>().Validate(path);

        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        List<string> warnings = [.. result.Warnings, .. services.GetServices<IControlsWarningSource>().SelectMany(s => s.Warnings(clock.GetUtcNow()))];

        foreach (var error in result.Errors) output.WriteLine($"error: {error}");
        foreach (var warning in warnings) output.WriteLine($"warning: {warning}");
        output.WriteLine(result.Set is null
            ? $"Controls for {component} are invalid ({result.Errors.Count} error(s))."
            : $"Controls for {component} are valid ({warnings.Count} warning(s)).");
        if (result.Set is null) return 1;
        if (!args.Contains(ConfirmSwitch, StringComparer.Ordinal)) return 0;

        var unconfirmed = UnconfirmedAsync(result.Set.ExceptionClaims(), services.GetServices<IControlExceptionVerifier>()).GetAwaiter().GetResult();
        foreach (var claim in unconfirmed)
        {
            output.WriteLine($"error: exception {claim.ExceptionId} for {claim.ControlId} {claim.Target?.ToString() ?? "(component)"} is not approved in the registry.");
        }

        output.WriteLine(unconfirmed.Count == 0 ? "Every cited exception is approved." : $"{unconfirmed.Count} cited exception(s) are not approved.");
        return unconfirmed.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// Returns the claims no enabled verifier confirms. With no enabled verifier every claim is unconfirmed, because
    /// the switch asks for proof of approval.
    /// </summary>
    private static async Task<IReadOnlyList<ExceptionClaim>> UnconfirmedAsync(IReadOnlyList<ExceptionClaim> claims, IEnumerable<IControlExceptionVerifier> verifiers)
    {
        if (claims.Count == 0) return [];
        using var timeout = new CancellationTokenSource(ConfirmTimeout);
        var confirmed = new HashSet<ExceptionClaim>();
        foreach (var verifier in verifiers.Where(v => v.IsEnabled)) confirmed.UnionWith(await verifier.ConfirmAsync(claims, timeout.Token));
        return [.. claims.Where(c => !confirmed.Contains(c))];
    }
}
