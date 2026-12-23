using Platform.Controls.Model;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Platform.Controls.Loading;

/// <summary>
/// A control a compliance profile requires (ADR-0011 decision 3).
/// </summary>
/// <param name="Control">Control id.</param>
/// <param name="MinimumMode">Lowest mode allowed.</param>
/// <param name="ExceptionsAllowed">Whether an approved exception may go below <paramref name="MinimumMode"/>.</param>
public sealed record RequiredControl(string Control, ControlMode MinimumMode, bool ExceptionsAllowed);

/// <summary>
/// The control rules of the active compliance profiles, composed strictest-wins as in ADR-0005: the highest minimum
/// mode, exceptions allowed only if every profile allows them, and the lowest exception length.
/// </summary>
public sealed class ProfileControlRules
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly Dictionary<string, RequiredControl> _required;

    private ProfileControlRules(IReadOnlyList<string> profiles, Dictionary<string, RequiredControl> required, int? maxExceptionDays)
    {
        Profiles = profiles;
        _required = required;
        MaxExceptionDays = maxExceptionDays;
    }

    /// <summary>No profiles: nothing is required.</summary>
    public static ProfileControlRules None { get; } = new([], [], null);

    /// <summary>Active profile ids.</summary>
    public IReadOnlyList<string> Profiles { get; }

    /// <summary>The lowest <c>maxExceptionDays</c> any profile sets, or <c>null</c> when none does.</summary>
    public int? MaxExceptionDays { get; }

    /// <summary>
    /// Returns what the profiles require of a control, if anything.
    /// </summary>
    /// <param name="controlId">Control id.</param>
    /// <returns>The composed requirement, or <c>null</c>.</returns>
    public RequiredControl? For(string controlId) => _required.GetValueOrDefault(controlId);

    /// <summary>
    /// Reads the control rules of the named profiles from <c>{directory}/{id}.yaml</c>. Only the control sections are
    /// read; the rest of each profile belongs to the components that use it.
    /// </summary>
    /// <param name="directory">Profile directory.</param>
    /// <param name="ids">Active profile ids.</param>
    /// <param name="errors">Receives problems (missing file, bad mode).</param>
    /// <returns>The composed rules.</returns>
    public static ProfileControlRules Load(string? directory, IReadOnlyList<string> ids, List<string> errors)
    {
        if (ids.Count == 0) return None;
        if (string.IsNullOrWhiteSpace(directory))
        {
            errors.Add("Compliance profiles are active but Controls:ProfilesDirectory is not set.");
            return None;
        }

        var required = new Dictionary<string, RequiredControl>(StringComparer.Ordinal);
        int? maxDays = null;
        foreach (var id in ids)
        {
            var path = Path.Combine(directory, $"{id}.yaml");
            if (!File.Exists(path))
            {
                errors.Add($"Profile '{id}' was not found at '{path}'.");
                continue;
            }

            ProfileDocument document;
            try
            {
                document = Deserializer.Deserialize<ProfileDocument?>(File.ReadAllText(path)) ?? new ProfileDocument();
            }
            catch (YamlException ex)
            {
                errors.Add($"Profile '{id}': {ex.InnerException?.Message ?? ex.Message}");
                continue;
            }

            if (document.MaxExceptionDays is { } days) maxDays = maxDays is null ? days : Math.Min(maxDays.Value, days);
            foreach (var entry in document.RequiredControls)
            {
                if (string.IsNullOrWhiteSpace(entry.Control) || !ControlModes.TryParse(entry.MinimumMode ?? "enforce", out var minimum))
                {
                    errors.Add($"Profile '{id}': required control '{entry.Control}' has an invalid control id or minimumMode '{entry.MinimumMode}'.");
                    continue;
                }

                var next = new RequiredControl(entry.Control, minimum, entry.ExceptionsAllowed);
                required[entry.Control] = required.TryGetValue(entry.Control, out var existing)
                    ? new RequiredControl(entry.Control, (ControlMode)Math.Max((int)existing.MinimumMode, (int)minimum), existing.ExceptionsAllowed && next.ExceptionsAllowed)
                    : next;
            }
        }

        return new ProfileControlRules(ids, required, maxDays);
    }

    /// <summary>
    /// The control sections of a profile file.
    /// </summary>
    private sealed class ProfileDocument
    {
        /// <summary>Controls the profile requires.</summary>
        public List<RequiredControlDocument> RequiredControls { get; set; } = [];

        /// <summary>Longest exception the profile allows.</summary>
        public int? MaxExceptionDays { get; set; }
    }

    /// <summary>
    /// A required control as written.
    /// </summary>
    private sealed class RequiredControlDocument
    {
        /// <summary>Control id.</summary>
        public string Control { get; set; } = string.Empty;

        /// <summary>Lowest mode allowed (default <c>enforce</c>).</summary>
        public string? MinimumMode { get; set; }

        /// <summary>Whether an exception may go below the minimum.</summary>
        public bool ExceptionsAllowed { get; set; }
    }
}
