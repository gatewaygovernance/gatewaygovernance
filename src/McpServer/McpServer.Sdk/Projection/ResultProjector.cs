using System.Text.Json.Nodes;
using McpServer.Sdk.Governance;

namespace McpServer.Sdk.Projection;

/// <summary>
/// How many properties left a result, by rule.
/// </summary>
/// <param name="Projected">Removed by persona projection (MS-04).</param>
/// <param name="Deidentified">Identifiers removed by de-identification (GR-07).</param>
public readonly record struct ProjectionCounts(int Projected, int Deidentified)
{
    /// <summary>Every property removed.</summary>
    public int Removed => Projected + Deidentified;

    /// <summary>
    /// Adds two counts.
    /// </summary>
    /// <param name="left">Left.</param>
    /// <param name="right">Right.</param>
    /// <returns>The sum.</returns>
    public static ProjectionCounts operator +(ProjectionCounts left, ProjectionCounts right) =>
        new(left.Projected + right.Projected, left.Deidentified + right.Deidentified);
}

/// <summary>
/// Applies minimum-necessary projection (MS-04) and de-identification (GR-07) to a structured result: every property
/// the caller's persona may not see, and every identifier the caller may not re-identify, is removed at any depth
/// before the result leaves the connector.
/// </summary>
public static class ResultProjector
{
    /// <summary>
    /// Removes the properties the caller may not receive.
    /// </summary>
    /// <param name="node">Structured result (changed in place).</param>
    /// <param name="shape">The result type's rules.</param>
    /// <param name="persona">The caller's persona.</param>
    /// <param name="audience">The persona's audience.</param>
    /// <param name="reidentify">Whether the caller may receive identifiers.</param>
    /// <returns>How many properties were removed, by rule.</returns>
    public static ProjectionCounts Project(JsonNode? node, ResultShape shape, string persona, string audience, bool reidentify)
    {
        switch (node)
        {
            case JsonArray array when shape.Items is { } items:
                return array.Aggregate(default(ProjectionCounts), (sum, item) => sum + Project(item, items, persona, audience, reidentify));
            case JsonObject value when shape.Items is { } items:
                return value.Aggregate(default(ProjectionCounts), (sum, property) => sum + Project(property.Value, items, persona, audience, reidentify));
            case JsonObject value:
                var counts = default(ProjectionCounts);
                foreach (var (name, field) in shape.Fields)
                {
                    if (!value.TryGetPropertyValue(name, out var child)) continue;
                    if (field.Visibility is { } rule && !Allows(rule, persona, audience))
                    {
                        value.Remove(name);
                        counts += new ProjectionCounts(1, 0);
                    }
                    else if (field.Identifier is not null && !reidentify)
                    {
                        value.Remove(name);
                        counts += new ProjectionCounts(0, 1);
                    }
                    else if (field.Shape is { } nested)
                    {
                        counts += Project(child, nested, persona, audience, reidentify);
                    }
                }

                return counts;
            default:
                return default;
        }
    }

    /// <summary>
    /// Returns whether a rule lets the viewer see a property.
    /// </summary>
    private static bool Allows(VisibleToAttribute rule, string persona, string audience) =>
        rule.Personas.Contains(persona, StringComparer.Ordinal) || string.Equals(rule.Audience, audience, StringComparison.Ordinal);
}
