using Microsoft.Extensions.Options;
using Platform.Controls.Reporting;

namespace LlmGateway.Pipeline.Inspection;

/// <summary>
/// Validates the inspection policy and suppressions at startup: tiers 1-4, and suppressions with an id, kind, model,
/// owner and reason that end within <see cref="LlmInspectionOptions.MaxSuppressionDays"/> days.
/// </summary>
/// <param name="clock">Clock.</param>
public sealed class InspectionOptionsValidator(TimeProvider clock) : IValidateOptions<LlmInspectionOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, LlmInspectionOptions options)
    {
        var errors = new List<string>();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        errors.AddRange(options.Policy.Where(r => r.Tier is < 1 or > 4).Select(r => $"Inspection:Policy tier {r.Tier} is not 1-4."));
        foreach (var s in options.Suppressions)
        {
            if (new[] { s.Id, s.Kind, s.Model, s.Owner, s.Reason }.Any(string.IsNullOrWhiteSpace)) errors.Add($"Suppression '{s.Id}' needs an id, kind, model, owner and reason.");
            if (s.Expires > today.AddDays(LlmInspectionOptions.MaxSuppressionDays)) errors.Add($"Suppression '{s.Id}' runs past {LlmInspectionOptions.MaxSuppressionDays} days.");
        }

        if (options.MaxInspectedCharacters < 1) errors.Add("Inspection:MaxInspectedCharacters must be positive.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>
/// Reports expired and soon-expiring suppressions in the controls report, so owners renew or remove them.
/// </summary>
/// <param name="options">Inspection options.</param>
public sealed class ModelSuppressionWarnings(IOptions<LlmInspectionOptions> options) : IControlsWarningSource
{
    /// <summary>Days before expiry a suppression is reported.</summary>
    public const int NoticeDays = 14;

    /// <inheritdoc />
    public IEnumerable<string> Warnings(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        foreach (var s in options.Value.Suppressions)
        {
            if (s.Expires < today)
            {
                yield return $"Inspection suppression {s.Id} ({s.Kind} on model {s.Model}, owner {s.Owner}) expired on {s.Expires:yyyy-MM-dd} and is ignored; remove or renew it.";
            }
            else if (s.Expires <= today.AddDays(NoticeDays))
            {
                yield return $"Inspection suppression {s.Id} ({s.Kind} on model {s.Model}, owner {s.Owner}) expires on {s.Expires:yyyy-MM-dd}.";
            }
        }
    }
}
