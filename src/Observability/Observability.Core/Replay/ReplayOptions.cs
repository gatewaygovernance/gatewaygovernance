namespace Observability.Core.Replay;

/// <summary>
/// Replay settings (<c>Observability:Replay</c>, OB-F15). Targets are named here by the operator; a request names a
/// target, never a URL, so the control plane calls only deployments it was configured for.
/// </summary>
public sealed class ReplayOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Observability:Replay";

    /// <summary>Replay targets by name.</summary>
    public Dictionary<string, ReplayTarget> Targets { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Replays one caller may start per hour; each costs model tokens.</summary>
    public int MaxPerHour { get; set; } = 20;

    /// <summary>
    /// Refuses unusable targets.
    /// </summary>
    /// <exception cref="InvalidOperationException">When a target is incomplete or not HTTPS.</exception>
    public void Validate()
    {
        if (MaxPerHour < 1) throw new InvalidOperationException($"{SectionName}:MaxPerHour must be at least 1.");
        foreach (var (name, target) in Targets)
        {
            var where = $"{SectionName}:Targets:{name}";
            if (target.AgentId == Guid.Empty) throw new InvalidOperationException($"{where}:AgentId is required.");
            if (!Uri.TryCreate(target.BaseUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException($"{where}:BaseUrl must be an absolute HTTPS URL.");
            if (string.IsNullOrWhiteSpace(target.Label)) throw new InvalidOperationException($"{where}:Label is required.");
            if (target.Tokens.Count == 0) throw new InvalidOperationException($"{where}:Tokens needs a token file for at least one persona.");
        }
    }
}

/// <summary>
/// A deployment of an agent with another prompt version or model, in the evaluation environment, reached on the
/// agent's own API as the harness identity (EV-F02, EV-I02).
/// </summary>
public sealed class ReplayTarget
{
    /// <summary>The agent this is a deployment of; only its traces replay here.</summary>
    public Guid AgentId { get; set; }

    /// <summary>The deployment's API.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>What it changes, shown in the comparison (e.g. <c>prompt v7</c> or <c>model gpt-x</c>).</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Harness token file per persona, mounted from the secret store.</summary>
    public Dictionary<string, string> Tokens { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Seconds a replayed turn may take.</summary>
    public int TimeoutSeconds { get; set; } = 120;
}
