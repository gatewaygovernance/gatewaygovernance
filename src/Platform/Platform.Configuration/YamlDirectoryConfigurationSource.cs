using Microsoft.Extensions.Configuration;
using YamlDotNet.RepresentationModel;

namespace Platform.Configuration;

/// <summary>
/// Loads every <c>*.yaml</c> / <c>*.yml</c> file in a directory (version-controlled configuration, MG-F06) into
/// configuration. Files are read in name order; lists with the same path in several files are concatenated, so one
/// identity provider per file works as well as one file listing them all.
/// </summary>
/// <param name="directory">Directory to read.</param>
/// <param name="reloadInterval">How often the files are checked for changes; <c>null</c> reads them once.</param>
public sealed class YamlDirectoryConfigurationSource(string directory, TimeSpan? reloadInterval = null) : IConfigurationSource
{
    /// <summary>Directory to read.</summary>
    public string Directory => directory;

    /// <inheritdoc />
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new YamlDirectoryConfigurationProvider(directory, reloadInterval);
}

/// <summary>
/// Flattens YAML documents into configuration keys (<c>identityProviders:0:id</c>).
/// </summary>
/// <param name="directory">Directory to read.</param>
/// <param name="reloadInterval">How often the files are checked for changes; <c>null</c> reads them once.</param>
public sealed class YamlDirectoryConfigurationProvider(string directory, TimeSpan? reloadInterval = null) : ConfigurationProvider, IDisposable
{
    private Timer? _timer;
    private string? _fingerprint;

    /// <inheritdoc />
    public override void Load()
    {
        LoadFiles();
        if (reloadInterval is { } interval && _timer is null) _timer = new Timer(_ => Reload(), null, interval, interval);
    }

    /// <inheritdoc />
    public void Dispose() => _timer?.Dispose();

    /// <summary>
    /// Re-reads the files when their content changed (a ConfigMap update swaps them in place) and signals the change.
    /// A change that does not parse keeps the previous configuration, so a bad commit cannot empty it.
    /// </summary>
    private void Reload()
    {
        try
        {
            if (Fingerprint() == _fingerprint) return;
            LoadFiles();
        }
        catch (Exception ex) when (ex is IOException or FormatException or YamlDotNet.Core.YamlException or UnauthorizedAccessException)
        {
            return;
        }

        OnReload();
    }

    /// <summary>
    /// The configuration files in name order.
    /// </summary>
    private IEnumerable<string> Files() =>
        System.IO.Directory.GetFiles(directory, "*.yaml").Concat(System.IO.Directory.GetFiles(directory, "*.yml")).Order(StringComparer.Ordinal);

    /// <summary>
    /// A hash of every file's name and content.
    /// </summary>
    private string Fingerprint()
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var file in Files())
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(file)));
            hash.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Reads and flattens every file.
    /// </summary>
    private void LoadFiles()
    {
        if (!System.IO.Directory.Exists(directory)) throw new DirectoryNotFoundException($"Configuration directory '{directory}' does not exist.");

        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var nextIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var fingerprint = Fingerprint();
        foreach (var file in Files())
        {
            var stream = new YamlStream();
            using (var reader = File.OpenText(file)) stream.Load(reader);
            foreach (var document in stream.Documents) Flatten(document.RootNode, null, data, nextIndex, file);
        }

        Data = data;
        _fingerprint = fingerprint;
    }

    /// <summary>
    /// Writes a node's scalars under its path; sequence items continue numbering from earlier files.
    /// </summary>
    private static void Flatten(YamlNode node, string? path, Dictionary<string, string?> data, Dictionary<string, int> nextIndex, string file)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (var (key, value) in mapping.Children)
                {
                    var name = ((YamlScalarNode)key).Value ?? throw new FormatException($"{file}: empty key at {node.Start}.");
                    Flatten(value, path is null ? name : ConfigurationPath.Combine(path, name), data, nextIndex, file);
                }

                break;
            case YamlSequenceNode sequence:
                var listPath = path ?? throw new FormatException($"{file}: a document cannot be a bare list.");
                foreach (var item in sequence.Children)
                {
                    var index = nextIndex.GetValueOrDefault(listPath);
                    nextIndex[listPath] = index + 1;
                    Flatten(item, ConfigurationPath.Combine(listPath, index.ToString(System.Globalization.CultureInfo.InvariantCulture)), data, nextIndex, file);
                }

                break;
            case YamlScalarNode scalar when path is not null:
                data[path] = scalar.Value is "~" or "null" && scalar.Style == YamlDotNet.Core.ScalarStyle.Plain ? null : scalar.Value;
                break;
        }
    }
}

/// <summary>
/// Registration helpers.
/// </summary>
public static class YamlConfigurationExtensions
{
    /// <summary>
    /// Adds every YAML file in a directory as configuration. A missing directory fails startup.
    /// </summary>
    /// <param name="builder">Configuration builder.</param>
    /// <param name="directory">Directory.</param>
    /// <param name="reloadInterval">How often the files are checked for changes; <c>null</c> reads them once.</param>
    /// <returns>The builder for chaining.</returns>
    public static IConfigurationBuilder AddYamlDirectory(this IConfigurationBuilder builder, string directory, TimeSpan? reloadInterval = null) =>
        builder.Add(new YamlDirectoryConfigurationSource(directory, reloadInterval));
}
