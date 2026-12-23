using Gateway.Core.Controls;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Guardrail.Claims;
using Platform.Guardrail.Detectors;
using Platform.Identity;

namespace Gateway.Inspection.Claims;

/// <summary>
/// Runs the configured detector packs over every claim of a validated token (HI-05), with the shared
/// <see cref="TokenClaimScanner"/>. Settings come from the HI-05 entry of the controls file, or from the deprecated
/// <c>Inspection:TokenClaims</c> section.
/// </summary>
public sealed class DetectorTokenClaimScreen : ITokenClaimScreen
{
    private readonly TokenClaimScanner _scanner;

    /// <summary>
    /// Creates the screen.
    /// </summary>
    /// <param name="catalog">Detector packs.</param>
    /// <param name="options">Inspection options (deprecated token claim settings).</param>
    /// <param name="controls">The gateway's controls (HI-05 settings), when registered.</param>
    /// <exception cref="InvalidOperationException">When a configured pack does not exist.</exception>
    public DetectorTokenClaimScreen(DetectorCatalog catalog, IOptions<InspectionOptions> options, IControls? controls = null)
    {
        var settings = controls?.SettingsFor<TokenClaimOptions>(GatewayControls.TokenClaimScreening) ?? options.Value.TokenClaims;
        var detectors = settings.Enabled
            ? settings.EffectivePacks.Select(p => catalog.Find(p) ?? throw new InvalidOperationException($"HI-05 token claim settings name unknown detector pack '{p}'.")).ToList()
            : [];
        _scanner = new TokenClaimScanner(detectors, settings.EffectiveIgnoredFindings);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Screen(ValidatedIdentity identity) => _scanner.Scan(identity.Claims);
}
