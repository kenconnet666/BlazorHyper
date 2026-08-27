using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed record PluginPackagePolicy(
    bool RequireSignature,
    bool AllowNativeLibraries,
    int MaximumFileCount,
    long MaximumExpandedBytes,
    IReadOnlySet<string> AllowedExtensions)
{
    public bool RequireGeneratedManifest { get; init; }
    private static readonly string[] DefaultExtensions =
    [
        ".dll", ".json", ".pdb", ".css", ".js", ".map", ".wasm",
        ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp",
        ".woff", ".woff2", ".ttf", ".md", ".txt"
    ];

    public static PluginPackagePolicy Development { get; } = new(
        RequireSignature: false,
        AllowNativeLibraries: true,
        MaximumFileCount: 10_000,
        MaximumExpandedBytes: 512L * 1024 * 1024,
        DefaultExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase));

    public static PluginPackagePolicy Production { get; } = new(
        RequireSignature: true,
        AllowNativeLibraries: false,
        MaximumFileCount: 5_000,
        MaximumExpandedBytes: 256L * 1024 * 1024,
        DefaultExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase))
    {
        RequireGeneratedManifest = true
    };
}

public interface IPluginSignatureVerifier
{
    ValueTask VerifyAsync(
        PluginManifest manifest,
        CancellationToken cancellationToken = default);
}

public sealed class EcdsaPluginSignatureVerifier(
    IReadOnlyDictionary<string, byte[]> trustedSubjectPublicKeys)
    : IPluginSignatureVerifier
{
    public ValueTask VerifyAsync(
        PluginManifest manifest,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PluginPackageSignature signature = manifest.Signature ??
            throw new PluginPackageVerificationException("Package signature is missing.");
        if (!string.Equals(signature.Algorithm, PluginManifestSecurity.EcdsaP256Sha256, StringComparison.Ordinal))
        {
            throw new PluginPackageVerificationException(
                $"Unsupported package signature algorithm '{signature.Algorithm}'.");
        }

        if (!trustedSubjectPublicKeys.TryGetValue(signature.Signer, out byte[]? publicKey))
        {
            throw new PluginPackageVerificationException(
                $"Plugin signer '{signature.Signer}' is not trusted.");
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(signature.Value);
        }
        catch (FormatException exception)
        {
            throw new PluginPackageVerificationException("Package signature is not valid Base64.", exception);
        }

        using ECDsa ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(publicKey, out int bytesRead);
        if (bytesRead != publicKey.Length || !ecdsa.VerifyHash(
                PluginManifestSecurity.ComputeSigningHash(
                    manifest,
                    signature.Algorithm,
                    signature.Signer),
                signatureBytes,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            throw new PluginPackageVerificationException("Package signature verification failed.");
        }

        return ValueTask.CompletedTask;
    }
}

public static class PluginPackageVerifier
{
    private static readonly HashSet<string> HashExcludedFiles = new(
        ["plugin.manifest.json", "plugin.signature"],
        StringComparer.OrdinalIgnoreCase);

    public static async ValueTask<PluginPackageVerificationResult> VerifyDirectoryAsync(
        string packageRoot,
        PluginManifest manifest,
        PluginPackagePolicy policy,
        IPluginSignatureVerifier? signatureVerifier = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(policy);
        ValidatePolicy(policy);

        if (policy.RequireGeneratedManifest && manifest.GeneratedSourceHash is null)
        {
            throw new PluginPackageVerificationException(
                "Production policy requires a generated source fingerprint.");
        }

        string root = Path.GetFullPath(packageRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException(root);
        }

        IReadOnlyList<FileInfo> files = EnumerateFilesWithoutReparsePoints(root);
        if (files.Count > policy.MaximumFileCount)
        {
            throw new PluginPackageVerificationException(
                $"Package contains {files.Count} files; limit is {policy.MaximumFileCount}.");
        }

        long expandedBytes = files.Sum(static file => file.Length);
        if (expandedBytes > policy.MaximumExpandedBytes)
        {
            throw new PluginPackageVerificationException(
                $"Expanded package is {expandedBytes} bytes; limit is {policy.MaximumExpandedBytes}.");
        }

        foreach (FileInfo file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string extension = file.Extension;
            if (!policy.AllowedExtensions.Contains(extension))
            {
                throw new PluginPackageVerificationException(
                    $"File extension '{extension}' is not allowed: {Path.GetRelativePath(root, file.FullName)}.");
            }

            if (string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase) &&
                !policy.AllowNativeLibraries && !IsManagedAssembly(file.FullName))
            {
                throw new PluginPackageVerificationException(
                    $"Native library is not allowed: {Path.GetRelativePath(root, file.FullName)}.");
            }
        }

        string entryAssembly = ResolveInsideRoot(root, manifest.EntryAssembly);
        if (!File.Exists(entryAssembly) || !IsManagedAssembly(entryAssembly))
        {
            throw new PluginPackageVerificationException(
                $"Entry assembly '{manifest.EntryAssembly}' is missing or is not managed.");
        }

        ContentHash computed = await ComputeContentHashAsync(root, files, cancellationToken)
            .ConfigureAwait(false);
        if (computed != manifest.ContentHash)
        {
            throw new PluginPackageVerificationException(
                $"Package content hash mismatch. Expected {manifest.ContentHash}, computed {computed}.");
        }

        if (policy.RequireGeneratedManifest)
        {
            PluginManifest generated = GeneratedPluginManifestLoader.LoadDirectory(root, computed);
            GeneratedPluginManifestLoader.VerifyFresh(manifest, generated);
        }

        if (policy.RequireSignature && manifest.Signature is null)
        {
            throw new PluginPackageVerificationException("Production policy requires a package signature.");
        }

        if (manifest.Signature is not null)
        {
            if (signatureVerifier is null)
            {
                throw new PluginPackageVerificationException(
                    "A package signature exists but no signature verifier was configured.");
            }

            await signatureVerifier.VerifyAsync(manifest, cancellationToken).ConfigureAwait(false);
        }

        return new PluginPackageVerificationResult(
            root,
            entryAssembly,
            computed,
            files.Count,
            expandedBytes,
            manifest.Signature is not null);
    }

    public static async ValueTask<ContentHash> ComputeContentHashAsync(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        string root = Path.GetFullPath(packageRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return await ComputeContentHashAsync(
                root,
                EnumerateFilesWithoutReparsePoints(root),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async ValueTask<ContentHash> ComputeContentHashAsync(
        string root,
        IReadOnlyList<FileInfo> files,
        CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] lengthBuffer = new byte[sizeof(long)];
        foreach (FileInfo file in files
                     .Where(file => !HashExcludedFiles.Contains(Path.GetFileName(file.FullName)))
                     .OrderBy(file => NormalizePath(Path.GetRelativePath(root, file.FullName)), StringComparer.Ordinal))
        {
            string relative = NormalizePath(Path.GetRelativePath(root, file.FullName));
            byte[] pathBytes = Encoding.UTF8.GetBytes(relative);
            BinaryPrimitives.WriteInt64LittleEndian(lengthBuffer, pathBytes.Length);
            hash.AppendData(lengthBuffer);
            hash.AppendData(pathBytes);
            BinaryPrimitives.WriteInt64LittleEndian(lengthBuffer, file.Length);
            hash.AppendData(lengthBuffer);

            await using FileStream stream = new(
                file.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                hash.AppendData(buffer.AsSpan(0, read));
            }
        }

        return new ContentHash(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    private static IReadOnlyList<FileInfo> EnumerateFilesWithoutReparsePoints(string root)
    {
        var files = new List<FileInfo>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out DirectoryInfo? directory))
        {
            foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new PluginPackageVerificationException(
                        $"Package contains a reparse point: {Path.GetRelativePath(root, entry.FullName)}.");
                }

                if (entry is DirectoryInfo child)
                {
                    pending.Push(child);
                }
                else if (entry is FileInfo file)
                {
                    files.Add(file);
                }
            }
        }

        return files;
    }

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            using var reader = new PEReader(stream);
            return reader.HasMetadata;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static string ResolveInsideRoot(string root, string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            throw new PluginPackageVerificationException("Plugin paths must be relative.");
        }

        string resolved = Path.GetFullPath(Path.Combine(root, relativePath));
        string prefix = root + Path.DirectorySeparatorChar;
        if (!resolved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new PluginPackageVerificationException("Plugin path escapes the package root.");
        }

        return resolved;
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    private static void ValidatePolicy(PluginPackagePolicy policy)
    {
        if (policy.MaximumFileCount <= 0 || policy.MaximumExpandedBytes <= 0 ||
            policy.AllowedExtensions.Count == 0)
        {
            throw new ArgumentException("Plugin package policy limits must be positive.", nameof(policy));
        }
    }
}

public sealed record PluginPackageVerificationResult(
    string PackageRoot,
    string EntryAssembly,
    ContentHash ContentHash,
    int FileCount,
    long ExpandedBytes,
    bool SignatureVerified);

public sealed class PluginPackageVerificationException : Exception
{
    public PluginPackageVerificationException(string message)
        : base(message)
    {
    }

    public PluginPackageVerificationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
