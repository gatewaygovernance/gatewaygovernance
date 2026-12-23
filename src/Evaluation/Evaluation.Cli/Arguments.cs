namespace Evaluation.Cli;

/// <summary>
/// Command-line arguments: a command, <c>--name value</c> options, and repeatable <c>--token persona=path</c>.
/// </summary>
/// <param name="Command">The command.</param>
/// <param name="Options">Options by name.</param>
/// <param name="Positionals">Arguments without a name.</param>
public sealed record Arguments(string Command, IReadOnlyDictionary<string, List<string>> Options, IReadOnlyList<string> Positionals)
{
    /// <summary>
    /// Parses arguments.
    /// </summary>
    /// <param name="args">Raw arguments.</param>
    /// <returns>The parsed arguments.</returns>
    public static Arguments Parse(IReadOnlyList<string> args)
    {
        var options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var positionals = new List<string>();
        for (var i = 1; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                positionals.Add(args[i]);
                continue;
            }

            var name = args[i][2..];
            var value = i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "true";
            if (!options.TryGetValue(name, out var values)) options[name] = values = [];
            values.Add(value);
        }

        return new Arguments(args.Count > 0 ? args[0] : "help", options, positionals);
    }

    /// <summary>
    /// A required option.
    /// </summary>
    /// <param name="name">Option name.</param>
    /// <returns>Its value.</returns>
    /// <exception cref="ArgumentException">When it is missing.</exception>
    public string Required(string name) => Optional(name) ?? throw new ArgumentException($"--{name} is required.");

    /// <summary>
    /// An optional option.
    /// </summary>
    /// <param name="name">Option name.</param>
    /// <returns>Its value, or <c>null</c>.</returns>
    public string? Optional(string name) => Options.TryGetValue(name, out var values) ? values[^1] : null;

    /// <summary>
    /// Every value of a repeatable option.
    /// </summary>
    /// <param name="name">Option name.</param>
    /// <returns>The values.</returns>
    public IReadOnlyList<string> All(string name) => Options.TryGetValue(name, out var values) ? values : [];

    /// <summary>
    /// Whether a flag is set.
    /// </summary>
    /// <param name="name">Flag name.</param>
    /// <returns><c>true</c> when set.</returns>
    public bool Flag(string name) => Optional(name) is "true";
}
