using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Registry.ConfigApplier;

/// <summary>
/// Reads configuration documents from the repository, rejecting unknown keys so typos fail the pipeline.
/// </summary>
internal static class ConfigReader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    /// <summary>
    /// Reads every <c>*.yaml</c> file in a subdirectory.
    /// </summary>
    /// <typeparam name="T">Document type.</typeparam>
    /// <param name="root">Configuration root.</param>
    /// <param name="subdirectory">Subdirectory, e.g. <c>servers</c>.</param>
    /// <returns>File name (without extension) and parsed document, in file-name order.</returns>
    public static IReadOnlyList<(string Name, T Document)> ReadAll<T>(string root, string subdirectory)
    {
        var directory = Path.Combine(root, subdirectory);
        if (!Directory.Exists(directory)) return [];

        return Directory.EnumerateFiles(directory, "*.yaml")
            .Order(StringComparer.Ordinal)
            .Select(path => (Path.GetFileNameWithoutExtension(path), Deserializer.Deserialize<T>(File.ReadAllText(path))))
            .ToList();
    }
}
