using System.Security.Cryptography;
using Platform.Identity.Plugins;

// Signs identity-provider plugin assemblies for the gateway (plan item 3.12).
//
//   keygen <private.pem> <public.pem>   create an ECDSA P-256 signing key pair (keep the private key in Key Vault / HSM)
//   sign <private.pem> <plugin.dll>...  write <plugin.dll>.sig and print the SHA-256 lines for IdentityPlugins:AllowedSha256
//   hash <plugin.dll>...                print SHA-256 only

return args switch
{
    ["keygen", var privatePath, var publicPath] => KeyGen(privatePath, publicPath),
    ["sign", var keyPath, .. var files] when files.Length > 0 => Sign(File.ReadAllText(keyPath), files),
    ["hash", .. var files] when files.Length > 0 => Hash(files),
    _ => Usage(),
};

// Creates an ECDSA P-256 key pair in PEM files.
static int KeyGen(string privatePath, string publicPath)
{
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllText(privatePath, key.ExportPkcs8PrivateKeyPem());
    File.WriteAllText(publicPath, key.ExportSubjectPublicKeyInfoPem());
    Console.WriteLine($"Wrote {privatePath} (secret) and {publicPath} (add to IdentityPlugins:TrustedSigningKeys).");
    return 0;
}

// Signs each file and prints its digest.
static int Sign(string privateKeyPem, string[] files)
{
    foreach (var file in files)
    {
        var content = File.ReadAllBytes(file);
        File.WriteAllText(file + PluginSignature.Extension, PluginSignature.Sign(content, privateKeyPem));
        Console.WriteLine($"{PluginSignature.Sha256(content)}  {Path.GetFileName(file)}");
    }

    return 0;
}

// Prints each file's digest.
static int Hash(string[] files)
{
    foreach (var file in files) Console.WriteLine($"{PluginSignature.Sha256(File.ReadAllBytes(file))}  {Path.GetFileName(file)}");
    return 0;
}

// Prints usage.
static int Usage()
{
    Console.Error.WriteLine("usage: keygen <private.pem> <public.pem> | sign <private.pem> <plugin.dll>... | hash <plugin.dll>...");
    return 2;
}
