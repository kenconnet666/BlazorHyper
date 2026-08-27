using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Cli;

internal static class PluginPackager
{
    private static readonly DateTimeOffset DeterministicZipTimestamp =
        new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static async ValueTask<PluginPackResult> PackAsync(
        string sourceDirectory,
        string archivePath,
        string? signer,
        string? signingKeyPath,
        CancellationToken cancellationToken)
    {
        string source = NormalizeDirectory(sourceDirectory);
        string archive = Path.GetFullPath(archivePath);
        EnsureArchiveOutsideSource(source, archive);
        if ((signer is null) != (signingKeyPath is null))
        {
            throw new ArgumentException("--signer and --signing-key must be supplied together.");
        }

        DirectoryInfo staging = Directory.CreateTempSubdirectory("blazorhyper-pack-");
        string? temporaryArchive = null;
        try
        {
            CopyDirectory(source, staging.FullName);
            ContentHash hash = await PluginPackageVerifier.ComputeContentHashAsync(
                    staging.FullName,
                    cancellationToken)
                .ConfigureAwait(false);
            PluginManifest manifest = GeneratedPluginManifestLoader.LoadDirectory(staging.FullName, hash);
            EcdsaPluginSignatureVerifier? signatureVerifier = null;
            if (signingKeyPath is not null)
            {
                string pem = await File.ReadAllTextAsync(
                        Path.GetFullPath(signingKeyPath),
                        cancellationToken)
                    .ConfigureAwait(false);
                using ECDsa key = ECDsa.Create();
                key.ImportFromPem(pem);
                manifest = PluginManifestSecurity.SignEcdsaP256(manifest, signer!, key);
                signatureVerifier = new EcdsaPluginSignatureVerifier(
                    new Dictionary<string, byte[]>
                    {
                        [signer!] = key.ExportSubjectPublicKeyInfo()
                    });
            }

            await PluginManifestJson.WriteAsync(
                    Path.Combine(staging.FullName, PluginManifestJson.FileName),
                    manifest,
                    cancellationToken)
                .ConfigureAwait(false);
            PluginPackagePolicy policy = manifest.Signature is null
                ? PluginPackagePolicy.Development
                : PluginPackagePolicy.Production;
            PluginPackageVerificationResult verified = await PluginPackageVerifier.VerifyDirectoryAsync(
                    staging.FullName,
                    manifest,
                    policy,
                    signatureVerifier,
                    cancellationToken)
                .ConfigureAwait(false);

            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            temporaryArchive = Path.Combine(
                Path.GetDirectoryName(archive)!,
                $".{Path.GetFileName(archive)}.{Guid.NewGuid():n}.tmp");
            await CreateArchiveAsync(staging.FullName, temporaryArchive, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryArchive, archive, overwrite: true);
            temporaryArchive = null;
            return new PluginPackResult(
                archive,
                manifest,
                verified.FileCount,
                verified.ExpandedBytes);
        }
        finally
        {
            if (temporaryArchive is not null && File.Exists(temporaryArchive)) File.Delete(temporaryArchive);
            if (staging.Exists) staging.Delete(recursive: true);
        }
    }

    public static async ValueTask<PluginVerifyResult> VerifyAsync(
        string packagePath,
        bool production,
        string? trustedKeyPath,
        CancellationToken cancellationToken)
    {
        string input = Path.GetFullPath(packagePath);
        DirectoryInfo? extractionRoot = null;
        string root;
        PluginPackagePolicy policy = production
            ? PluginPackagePolicy.Production
            : PluginPackagePolicy.Development;
        try
        {
            if (Directory.Exists(input))
            {
                root = input;
            }
            else if (File.Exists(input))
            {
                extractionRoot = Directory.CreateTempSubdirectory("blazorhyper-verify-");
                PluginStagedDirectory staged = await PluginArchiveStager.StageAsync(
                        input,
                        extractionRoot.FullName,
                        new PluginEntryId("verify"),
                        new PluginGeneration(1),
                        policy,
                        cancellationToken)
                    .ConfigureAwait(false);
                root = staged.Path;
            }
            else
            {
                throw new FileNotFoundException("Plugin package was not found.", input);
            }

            PluginManifest manifest = await PluginManifestJson.ReadAsync(
                    Path.Combine(root, PluginManifestJson.FileName),
                    cancellationToken)
                .ConfigureAwait(false);
            ContentHash hash = await PluginPackageVerifier.ComputeContentHashAsync(root, cancellationToken)
                .ConfigureAwait(false);
            PluginManifest generated = GeneratedPluginManifestLoader.LoadDirectory(root, hash);
            GeneratedPluginManifestLoader.VerifyFresh(manifest, generated);
            IReadOnlyList<PluginDiagnostic> diagnostics = PluginManifestValidator.Validate(
                new PluginProfileEntry(new PluginEntryId("verify"), manifest, true, new JsonObject()),
                new SemanticVersion("0.1.0"));
            PluginDiagnostic[] errors = diagnostics
                .Where(static diagnostic => diagnostic.Severity == PluginDiagnosticSeverity.Error)
                .ToArray();
            if (errors.Length != 0)
            {
                throw new PluginPackageVerificationException(
                    string.Join("; ", errors.Select(static error => $"{error.Code}: {error.Message}")));
            }

            IPluginSignatureVerifier? signatureVerifier = null;
            if (manifest.Signature is not null)
            {
                if (trustedKeyPath is null)
                {
                    throw new PluginPackageVerificationException(
                        "Signed package verification requires --trusted-key PATH.");
                }
                string pem = await File.ReadAllTextAsync(
                        Path.GetFullPath(trustedKeyPath),
                        cancellationToken)
                    .ConfigureAwait(false);
                using ECDsa key = ECDsa.Create();
                key.ImportFromPem(pem);
                signatureVerifier = new EcdsaPluginSignatureVerifier(
                    new Dictionary<string, byte[]>
                    {
                        [manifest.Signature.Signer] = key.ExportSubjectPublicKeyInfo()
                    });
            }

            PluginPackageVerificationResult verified = await PluginPackageVerifier.VerifyDirectoryAsync(
                    root,
                    manifest,
                    policy,
                    signatureVerifier,
                    cancellationToken)
                .ConfigureAwait(false);
            return new PluginVerifyResult(input, manifest, verified.FileCount, verified.ExpandedBytes);
        }
        finally
        {
            if (extractionRoot is { Exists: true }) extractionRoot.Delete(recursive: true);
        }
    }

    private static async ValueTask CreateArchiveAsync(
        string source,
        string archivePath,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            archivePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                     .OrderBy(path => Path.GetRelativePath(source, path), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            ZipArchiveEntry entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
            entry.LastWriteTime = DeterministicZipTimestamp;
            entry.ExternalAttributes = 0;
            await using Stream target = entry.Open();
            await using FileStream input = new(
                file,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }
        archive.Dispose();
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string NormalizeDirectory(string path)
    {
        string full = Path.GetFullPath(path).TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException(full);
        return full;
    }

    private static void EnsureArchiveOutsideSource(string source, string archive)
    {
        string prefix = source + Path.DirectorySeparatorChar;
        if (archive.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The output archive must be outside the package source directory.");
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        var pending = new Stack<(DirectoryInfo Source, string Destination)>();
        pending.Push((new DirectoryInfo(source), destination));
        while (pending.TryPop(out (DirectoryInfo Source, string Destination) item))
        {
            Directory.CreateDirectory(item.Destination);
            foreach (FileSystemInfo entry in item.Source.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new PluginPackageVerificationException(
                        $"Package source contains a reparse point: {entry.FullName}");
                }
                string target = Path.Combine(item.Destination, entry.Name);
                if (entry is DirectoryInfo directory) pending.Push((directory, target));
                else if (entry is FileInfo file) file.CopyTo(target, overwrite: false);
            }
        }
    }
}

internal sealed record PluginPackResult(
    string Archive,
    PluginManifest Manifest,
    int FileCount,
    long ExpandedBytes);

internal sealed record PluginVerifyResult(
    string Package,
    PluginManifest Manifest,
    int FileCount,
    long ExpandedBytes);
