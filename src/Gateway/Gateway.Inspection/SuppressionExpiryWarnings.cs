using Microsoft.Extensions.Options;
using Platform.Controls.Reporting;

namespace Gateway.Inspection;

/// <summary>
/// Reports suppressions that have expired (and are ignored) or expire soon, so their owners renew or remove them
/// (GR-F05, ADR-0015 decision 4).
/// </summary>
/// <param name="options">Inspection options.</param>
public sealed class SuppressionExpiryWarnings(IOptions<InspectionOptions> options) : IControlsWarningSource
{
    /// <summary>Days before expiry from which a suppression is reported.</summary>
    public const int NoticeDays = 14;

    /// <inheritdoc />
    public IEnumerable<string> Warnings(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        foreach (var s in options.Value.Suppressions.OrderBy(s => s.Expires).ThenBy(s => s.Id, StringComparer.Ordinal))
        {
            var scope = s.Tool is null ? s.Server : $"{s.Server}/{s.Tool}";
            if (s.Expires < today) yield return $"Inspection suppression {s.Id} ({s.Kind} on {scope}, owner {s.Owner}) expired on {s.Expires:yyyy-MM-dd} and is ignored; remove or renew it.";
            else if (s.Expires < today.AddDays(NoticeDays)) yield return $"Inspection suppression {s.Id} ({s.Kind} on {scope}, owner {s.Owner}) expires on {s.Expires:yyyy-MM-dd}.";
        }
    }
}
