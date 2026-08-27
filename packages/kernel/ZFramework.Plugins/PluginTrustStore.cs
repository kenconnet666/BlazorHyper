using System.Security.Cryptography;

namespace ZFramework.Plugins;

public sealed class PluginTrustStore
{
    private readonly string _root;

    public PluginTrustStore(string storeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeRoot);
        _root = Path.Combine(Path.GetFullPath(storeRoot), "trust");
    }

    public async ValueTask AddAsync(
        string signer,
        string publicKeyPath,
        CancellationToken cancellationToken = default)
    {
        string safeSigner = SafeSigner(signer);
        string source = Path.GetFullPath(publicKeyPath);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException("Trusted public key was not found.", source);
        }
        string pem = await File.ReadAllTextAsync(source, cancellationToken).ConfigureAwait(false);
        using ECDsa key = ECDsa.Create();
        key.ImportFromPem(pem);
        string canonical = key.ExportSubjectPublicKeyInfoPem();
        Directory.CreateDirectory(_root);
        await AtomicWriteAsync(
            Path.Combine(_root, safeSigner + ".pem"),
            canonical,
            cancellationToken).ConfigureAwait(false);
    }

    public void Remove(string signer)
    {
        string path = Path.Combine(_root, SafeSigner(signer) + ".pem");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Trusted signer '{signer}' is not registered.", path);
        }
        File.Delete(path);
    }

    public IReadOnlyList<string> List() => Directory.Exists(_root)
        ? Directory.EnumerateFiles(_root, "*.pem", SearchOption.TopDirectoryOnly)
            .Select(static path => Path.GetFileNameWithoutExtension(path)!)
            .OrderBy(static signer => signer, StringComparer.Ordinal)
            .ToArray()
        : [];

    public async ValueTask<IPluginSignatureVerifier> CreateVerifierAsync(
        CancellationToken cancellationToken = default)
    {
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string signer in List())
        {
            string pem = await File.ReadAllTextAsync(
                    Path.Combine(_root, signer + ".pem"),
                    cancellationToken)
                .ConfigureAwait(false);
            using ECDsa key = ECDsa.Create();
            key.ImportFromPem(pem);
            keys.Add(signer, key.ExportSubjectPublicKeyInfo());
        }
        return new EcdsaPluginSignatureVerifier(keys);
    }

    private static string SafeSigner(string signer) =>
        new ZFramework.Abstractions.PluginEntryId(signer).Value;

    private static async ValueTask AtomicWriteAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, content, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
