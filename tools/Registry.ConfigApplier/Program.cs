using Registry.ConfigApplier;

// Entry point: validate configuration, then apply servers and personas before contracts (contracts reference both).
// --emit-egress-values <server-key> instead writes the isolation chart's egress values for one server and exits.
try
{
    if (Array.IndexOf(args, EgressValuesWriter.Flag) is var flag and >= 0)
    {
        var directory = Array.IndexOf(args, "--config-dir") is var dir and >= 0 && dir + 1 < args.Length ? args[dir + 1] : "config";
        var key = flag + 1 < args.Length ? args[flag + 1] : throw new ArgumentException($"{EgressValuesWriter.Flag} needs a server key.");
        EgressValuesWriter.Write([.. ConfigReader.ReadAll<ServerDocument>(directory, "servers").Select(s => s.Document)], key, Console.Out);
        return 0;
    }

    var options = ApplierOptions.Parse(args);
    var servers = ConfigReader.ReadAll<ServerDocument>(options.ConfigDirectory, "servers");
    var personas = ConfigReader.ReadAll<PersonaFileDocument>(options.ConfigDirectory, "personas");
    var models = ConfigReader.ReadAll<ModelFileDocument>(options.ConfigDirectory, "models");
    var contracts = ConfigReader.ReadAll<ContractDocument>(options.ConfigDirectory, "contracts");
    Console.WriteLine($"Applying {servers.Count} server(s), {personas.Count} persona file(s) and {contracts.Count} contract file(s) from commit {options.Commit ?? "(unknown)"}{(options.DryRun ? " [dry run]" : string.Empty)}.");

    using var client = new RegistryClient(options);
    await new ServerConfigApplier(client, options).ApplyAsync(servers, Console.Out);
    await new PersonaConfigApplier(client, options).ApplyAsync(personas, Console.Out);
    await new ModelConfigApplier(client, options).ApplyAsync(models, Console.Out);
    await new ContractConfigApplier(client, options).ApplyAsync(contracts, Console.Out);
    return 0;
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or YamlDotNet.Core.YamlException)
{
    Console.Error.WriteLine($"Config apply failed: {ex.Message}");
    return 1;
}
