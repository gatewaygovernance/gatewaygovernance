using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Serialization;

namespace Registry.Infrastructure.Compliance;

/// <summary>
/// Reads compliance profile YAML files from the configuration directory.
/// </summary>
public static class ComplianceProfileLoader
{
    /// <summary>
    /// Loads and parses one profile file.
    /// </summary>
    /// <param name="path">Path to the YAML file.</param>
    /// <returns>The parsed profile (not yet validated or composed).</returns>
    /// <exception cref="ComplianceProfileException">When the file cannot be parsed.</exception>
    public static ComplianceProfile LoadFile(string path)
    {
        try
        {
            return ComplianceProfileMapper.ToDomain(YamlReader.Deserialize<ProfileDocument>(File.ReadAllText(path)));
        }
        catch (Exception ex) when (ex is InvalidDataException or DomainRuleException)
        {
            throw new ComplianceProfileException([$"{Path.GetFileName(path)}: {ex.Message}"]);
        }
    }

    /// <summary>
    /// Loads the profiles named in <paramref name="activeIds"/> from <c>{directory}/{id}.yaml</c>.
    /// </summary>
    /// <param name="directory">Profile directory.</param>
    /// <param name="activeIds">Profile ids to load.</param>
    /// <returns>The loaded profiles in the requested order.</returns>
    /// <exception cref="ComplianceProfileException">When a file is missing, unparsable, or declares a different id.</exception>
    public static IReadOnlyList<ComplianceProfile> LoadActive(string directory, IReadOnlyList<string> activeIds)
    {
        var errors = new List<string>();
        var profiles = new List<ComplianceProfile>();

        foreach (var id in activeIds)
        {
            var path = Path.Combine(directory, $"{id}.yaml");
            if (!File.Exists(path))
            {
                errors.Add($"Active profile '{id}' was not found at '{path}'.");
                continue;
            }

            var profile = LoadFile(path);
            if (profile.Id != id)
            {
                errors.Add($"File '{id}.yaml' declares id '{profile.Id}'; the file name and id must match.");
                continue;
            }

            profiles.Add(profile);
        }

        if (errors.Count > 0) throw new ComplianceProfileException(errors);
        return profiles;
    }
}
