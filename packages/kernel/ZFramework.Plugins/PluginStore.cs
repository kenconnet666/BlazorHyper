using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed class PluginStore
{
    private const string ProfileSchema = "blazorhyper.store-profile/v1";
    private const string PointerSchema = "blazorhyper.store-pointer/v1";
    private const long MaximumMetadataBytes = 4 * 1024 * 1024;
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PluginStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Trust = new PluginTrustStore(_root);
    }

    public string Root => _root;
    public PluginTrustStore Trust { get; }

    public ValueTask<InstalledPluginPackage> InstallAsync(
        string archivePath,
        string entryId,
        bool enable = false,
        bool development = false,
        JsonObject? configuration = null,
        CancellationToken cancellationToken = default) => MutateAsync(
        async token =>
        {
            PluginStoreProfile current = await ReadActiveProfileAsync(token).ConfigureAwait(false);
            var id = new PluginEntryId(entryId);
            if (current.Entries.Any(entry => entry.EntryId == id))
            {
                throw new InvalidOperationException(
                    $"Profile entry '{id}' already exists; use upgrade.");
            }
            InstalledPluginPackage installed = await InstallCoreAsync(
                archivePath,
                id,
                development,
                token).ConfigureAwait(false);
            var entry = new PluginStoreProfileEntry(
                id,
                installed.Manifest.Id,
                installed.Manifest.Version,
                installed.Manifest.ContentHash,
                enable,
                configuration?.DeepClone() as JsonObject ?? new JsonObject());
            await CommitProfileAsync(
                [.. current.Entries, entry],
                token).ConfigureAwait(false);
            return installed;
        },
        cancellationToken);

    public ValueTask<InstalledPluginPackage> UpgradeAsync(
        string entryId,
        string archivePath,
        bool development = false,
        CancellationToken cancellationToken = default) => MutateAsync(
        async token =>
        {
            PluginStoreProfile current = await ReadActiveProfileAsync(token).ConfigureAwait(false);
            var id = new PluginEntryId(entryId);
            PluginStoreProfileEntry existing = current.Entries
                .SingleOrDefault(entry => entry.EntryId == id) ??
                throw new KeyNotFoundException($"Profile entry '{id}' does not exist.");
            InstalledPluginPackage installed = await InstallCoreAsync(
                archivePath,
                id,
                development,
                token).ConfigureAwait(false);
            if (installed.Manifest.Id != existing.PluginId)
            {
                throw new InvalidOperationException(
                    $"Upgrade package '{installed.Manifest.Id}' does not match '{existing.PluginId}'.");
            }
            PluginStoreProfileEntry replacement = existing with
            {
                Version = installed.Manifest.Version,
                ContentHash = installed.Manifest.ContentHash
            };
            await CommitProfileAsync(
                current.Entries.Select(entry => entry.EntryId == id ? replacement : entry).ToArray(),
                token).ConfigureAwait(false);
            return installed;
        },
        cancellationToken);

    public ValueTask<PluginStoreProfile> SetEnabledAsync(
        string entryId,
        bool enabled,
        CancellationToken cancellationToken = default) => MutateAsync(
        async token =>
        {
            PluginStoreProfile current = await ReadActiveProfileAsync(token).ConfigureAwait(false);
            var id = new PluginEntryId(entryId);
            if (!current.Entries.Any(entry => entry.EntryId == id))
            {
                throw new KeyNotFoundException($"Profile entry '{id}' does not exist.");
            }
            PluginStoreProfileEntry[] next = current.Entries
                .Select(entry => entry.EntryId == id ? entry with { Enabled = enabled } : entry)
                .ToArray();
            return await CommitProfileAsync(next, token).ConfigureAwait(false);
        },
        cancellationToken);

    public ValueTask<PluginStoreProfile> RollbackAsync(
        CancellationToken cancellationToken = default) => MutateAsync(
        async token =>
        {
            long active = await ReadRequiredPointerAsync("active", token).ConfigureAwait(false);
            long previous = await ReadRequiredPointerAsync("last-known-good", token)
                .ConfigureAwait(false);
            PluginStoreProfile profile = await ReadProfileAsync(previous, token).ConfigureAwait(false);
            await WritePointerAsync("active", previous, token).ConfigureAwait(false);
            await WritePointerAsync("last-known-good", active, token).ConfigureAwait(false);
            return profile;
        },
        cancellationToken);

    public ValueTask<PluginStoreProfile> RestoreLastKnownGoodAsync(
        CancellationToken cancellationToken = default) => MutateAsync(
        async token =>
        {
            long previous = await ReadRequiredPointerAsync("last-known-good", token)
                .ConfigureAwait(false);
            PluginStoreProfile profile = await ReadProfileAsync(previous, token).ConfigureAwait(false);
            await WritePointerAsync("active", previous, token).ConfigureAwait(false);
            return profile;
        },
        cancellationToken);

    public async ValueTask<PluginStoreProfile> ReadActiveProfileAsync(
        CancellationToken cancellationToken = default)
    {
        long? revision = await ReadPointerAsync("active", cancellationToken).ConfigureAwait(false);
        return revision is null
            ? new PluginStoreProfile(0, [], DateTimeOffset.UnixEpoch)
            : await ReadProfileAsync(revision.Value, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PluginStoreProfileEntry> InspectAsync(
        string entryId,
        CancellationToken cancellationToken = default)
    {
        var id = new PluginEntryId(entryId);
        PluginStoreProfile profile = await ReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        return profile.Entries.SingleOrDefault(entry => entry.EntryId == id) ??
               throw new KeyNotFoundException($"Profile entry '{id}' does not exist.");
    }

    public async ValueTask<IReadOnlyList<PluginStoreRuntimeEntry>> LoadRuntimeEntriesAsync(
        bool production,
        CancellationToken cancellationToken = default)
    {
        PluginStoreProfile profile = await ReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        PluginPackagePolicy policy = production
            ? PluginPackagePolicy.Production
            : PluginPackagePolicy.Development;
        IPluginSignatureVerifier verifier = await Trust.CreateVerifierAsync(cancellationToken)
            .ConfigureAwait(false);
        var result = new List<PluginStoreRuntimeEntry>();
        foreach (PluginStoreProfileEntry entry in profile.Entries.Where(static entry => entry.Enabled))
        {
            (PluginManifest manifest, string stage) = await VerifyEntryAsync(
                entry,
                policy,
                verifier,
                cancellationToken).ConfigureAwait(false);
            var profileEntry = new PluginProfileEntry(
                entry.EntryId,
                manifest,
                true,
                entry.Configuration.DeepClone().AsObject());
            result.Add(new PluginStoreRuntimeEntry(
                profileEntry,
                PluginAssemblySource.Create(
                    entry.EntryId,
                    Path.Combine(stage, manifest.EntryAssembly),
                    manifest.EntryType),
                stage));
        }
        return result;
    }

    public async ValueTask<PluginStoreDoctorResult> DoctorAsync(
        bool production = true,
        CancellationToken cancellationToken = default)
    {
        var diagnostics = new List<string>();
        long? active = null;
        long? lastKnownGood = null;
        var validProfiles = new HashSet<long>();
        try
        {
            active = await ReadPointerAsync("active", cancellationToken).ConfigureAwait(false);
            lastKnownGood = await ReadPointerAsync("last-known-good", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            diagnostics.Add(exception.ToString());
        }

        PluginPackagePolicy policy = production
            ? PluginPackagePolicy.Production
            : PluginPackagePolicy.Development;
        IPluginSignatureVerifier verifier = await Trust.CreateVerifierAsync(cancellationToken)
            .ConfigureAwait(false);
        string profiles = Path.Combine(_root, "profiles");
        if (Directory.Exists(profiles))
        {
            foreach (string file in Directory.EnumerateFiles(
                         profiles,
                         "*.json",
                         SearchOption.TopDirectoryOnly))
            {
                if (!long.TryParse(Path.GetFileNameWithoutExtension(file), out long revision))
                {
                    diagnostics.Add($"Invalid profile filename: {Path.GetFileName(file)}");
                    continue;
                }
                try
                {
                    PluginStoreProfile profile = await ReadProfileAsync(revision, cancellationToken)
                        .ConfigureAwait(false);
                    foreach (PluginStoreProfileEntry entry in profile.Entries)
                    {
                        _ = await VerifyEntryAsync(
                            entry,
                            policy,
                            verifier,
                            cancellationToken).ConfigureAwait(false);
                    }
                    validProfiles.Add(revision);
                }
                catch (Exception exception)
                {
                    diagnostics.Add($"Profile {revision}: {exception}");
                }
            }
        }

        if (active is not null && !validProfiles.Contains(active.Value))
        {
            diagnostics.Add($"Active pointer references invalid profile {active.Value}.");
        }
        if (lastKnownGood is not null && !validProfiles.Contains(lastKnownGood.Value))
        {
            diagnostics.Add($"Last-known-good pointer references invalid profile {lastKnownGood.Value}.");
        }
        if (Directory.Exists(_root))
        {
            foreach (string temporary in Directory.EnumerateFiles(
                         _root,
                         "*.tmp",
                         SearchOption.AllDirectories))
            {
                diagnostics.Add($"Orphan temporary file: {Path.GetRelativePath(_root, temporary)}");
            }
        }
        return new PluginStoreDoctorResult(
            diagnostics.Count == 0,
            active,
            lastKnownGood,
            diagnostics);
    }

    public async ValueTask RecoverAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_root);
            await using StoreLock storeLock = await StoreLock.AcquireAsync(_root, cancellationToken)
                .ConfigureAwait(false);
            foreach (string temporary in Directory.EnumerateFiles(
                         _root,
                         "*.tmp",
                         SearchOption.AllDirectories))
            {
                File.Delete(temporary);
            }
            long? active = await ReadPointerAsync("active", cancellationToken).ConfigureAwait(false);
            if (active is not null)
            {
                _ = await ReadProfileAsync(active.Value, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<InstalledPluginPackage> InstallCoreAsync(
        string archivePath,
        PluginEntryId entryId,
        bool development,
        CancellationToken cancellationToken)
    {
        PluginPackagePolicy policy = development
            ? PluginPackagePolicy.Development
            : PluginPackagePolicy.Production;
        string incoming = Path.Combine(_root, "incoming", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(incoming);
        try
        {
            PluginStagedDirectory staged = await PluginArchiveStager.StageAsync(
                    archivePath,
                    incoming,
                    entryId,
                    new PluginGeneration(1),
                    policy,
                    cancellationToken)
                .ConfigureAwait(false);
            PluginManifest manifest = await PluginManifestJson.ReadAsync(
                    Path.Combine(staged.Path, PluginManifestJson.FileName),
                    cancellationToken)
                .ConfigureAwait(false);
            IPluginSignatureVerifier verifier = await Trust.CreateVerifierAsync(cancellationToken)
                .ConfigureAwait(false);
            PluginPackageVerificationResult verified =
                await PluginPackageVerifier.VerifyDirectoryAsync(
                        staged.Path,
                        manifest,
                        policy,
                        verifier,
                        cancellationToken)
                    .ConfigureAwait(false);

            string archive = ArchivePath(manifest.Id, manifest.Version, manifest.ContentHash);
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            string archiveDigest = await ComputeFileSha256Async(
                Path.GetFullPath(archivePath),
                cancellationToken).ConfigureAwait(false);
            if (!File.Exists(archive))
            {
                string temporaryArchive = archive + "." + Guid.NewGuid().ToString("n") + ".tmp";
                try
                {
                    File.Copy(Path.GetFullPath(archivePath), temporaryArchive, overwrite: false);
                    File.Move(temporaryArchive, archive, overwrite: false);
                    await AtomicWriteTextAsync(
                        ArchiveDigestPath(archive),
                        archiveDigest,
                        cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    if (File.Exists(archive)) File.Delete(archive);
                    if (File.Exists(ArchiveDigestPath(archive))) File.Delete(ArchiveDigestPath(archive));
                    throw;
                }
                finally
                {
                    if (File.Exists(temporaryArchive)) File.Delete(temporaryArchive);
                }
            }
            else
            {
                await VerifyArchiveAsync(archive, cancellationToken).ConfigureAwait(false);
            }

            string stage = StagePath(manifest.Id, manifest.Version, manifest.ContentHash);
            Directory.CreateDirectory(Path.GetDirectoryName(stage)!);
            if (Directory.Exists(stage))
            {
                Directory.Delete(staged.Path, recursive: true);
            }
            else
            {
                Directory.Move(staged.Path, stage);
            }
            return new InstalledPluginPackage(
                manifest,
                archive,
                stage,
                verified.FileCount,
                verified.ExpandedBytes);
        }
        finally
        {
            if (Directory.Exists(incoming)) Directory.Delete(incoming, recursive: true);
        }
    }

    private async ValueTask<(PluginManifest Manifest, string Stage)> VerifyEntryAsync(
        PluginStoreProfileEntry entry,
        PluginPackagePolicy policy,
        IPluginSignatureVerifier verifier,
        CancellationToken cancellationToken)
    {
        string stage = StagePath(entry.PluginId, entry.Version, entry.ContentHash);
        await VerifyArchiveAsync(
            ArchivePath(entry.PluginId, entry.Version, entry.ContentHash),
            cancellationToken).ConfigureAwait(false);
        PluginManifest manifest = await PluginManifestJson.ReadAsync(
                Path.Combine(stage, PluginManifestJson.FileName),
                cancellationToken)
            .ConfigureAwait(false);
        if (manifest.Id != entry.PluginId ||
            manifest.Version != entry.Version ||
            manifest.ContentHash != entry.ContentHash)
        {
            throw new PluginPackageVerificationException(
                $"Profile entry '{entry.EntryId}' does not match its staged manifest.");
        }
        await PluginPackageVerifier.VerifyDirectoryAsync(
                stage,
                manifest,
                policy,
                verifier,
                cancellationToken)
            .ConfigureAwait(false);
        return (manifest, stage);
    }

    private async ValueTask<PluginStoreProfile> CommitProfileAsync(
        IReadOnlyList<PluginStoreProfileEntry> entries,
        CancellationToken cancellationToken)
    {
        long revision = NextRevision();
        var profile = new PluginStoreProfile(
            revision,
            entries.OrderBy(static entry => entry.EntryId.Value, StringComparer.Ordinal).ToArray(),
            DateTimeOffset.UtcNow);
        await WriteProfileAsync(profile, cancellationToken).ConfigureAwait(false);
        long? active = await ReadPointerAsync("active", cancellationToken).ConfigureAwait(false);
        if (active is not null)
        {
            await WritePointerAsync("last-known-good", active.Value, cancellationToken)
                .ConfigureAwait(false);
        }
        await WritePointerAsync("active", revision, cancellationToken).ConfigureAwait(false);
        return profile;
    }

    private async ValueTask<PluginStoreProfile> ReadProfileAsync(
        long revision,
        CancellationToken cancellationToken)
    {
        JsonObject document = await ReadObjectAsync(ProfilePath(revision), cancellationToken)
            .ConfigureAwait(false);
        if (document["schema"]?.GetValue<string>() != ProfileSchema ||
            document["revision"]?.GetValue<long>() != revision)
        {
            throw new PluginPackageVerificationException(
                $"Plugin profile revision '{revision}' has an invalid schema or identity.");
        }
        JsonArray entries = document["entries"] as JsonArray ??
                            throw new PluginPackageVerificationException("Plugin profile entries are missing.");
        var parsed = new List<PluginStoreProfileEntry>(entries.Count);
        foreach (JsonNode? node in entries)
        {
            JsonObject item = node as JsonObject ??
                              throw new PluginPackageVerificationException("Plugin profile entry is invalid.");
            parsed.Add(new PluginStoreProfileEntry(
                new PluginEntryId(RequiredString(item, "entryId")),
                new PluginId(RequiredString(item, "pluginId")),
                new SemanticVersion(RequiredString(item, "version")),
                new ContentHash(RequiredString(item, "contentHash")),
                item["enabled"]?.GetValue<bool>() ?? false,
                item["configuration"]?.DeepClone() as JsonObject ?? new JsonObject()));
        }
        if (parsed.Select(static entry => entry.EntryId).Distinct().Count() != parsed.Count)
        {
            throw new PluginPackageVerificationException("Plugin profile contains duplicate entry IDs.");
        }
        return new PluginStoreProfile(
            revision,
            parsed,
            document["createdAt"]?.GetValue<DateTimeOffset>() ?? DateTimeOffset.UnixEpoch);
    }

    private async ValueTask WriteProfileAsync(
        PluginStoreProfile profile,
        CancellationToken cancellationToken)
    {
        var entries = new JsonArray(profile.Entries.Select(entry => (JsonNode)new JsonObject
        {
            ["entryId"] = entry.EntryId.Value,
            ["pluginId"] = entry.PluginId.Value,
            ["version"] = entry.Version.Value,
            ["contentHash"] = entry.ContentHash.Value,
            ["enabled"] = entry.Enabled,
            ["configuration"] = entry.Configuration.DeepClone()
        }).ToArray());
        await AtomicWriteJsonAsync(
            ProfilePath(profile.Revision),
            new JsonObject
            {
                ["schema"] = ProfileSchema,
                ["revision"] = profile.Revision,
                ["createdAt"] = profile.CreatedAt,
                ["entries"] = entries
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<long?> ReadPointerAsync(
        string name,
        CancellationToken cancellationToken)
    {
        string path = PointerPath(name);
        if (!File.Exists(path)) return null;
        JsonObject document = await ReadObjectAsync(path, cancellationToken).ConfigureAwait(false);
        if (document["schema"]?.GetValue<string>() != PointerSchema)
        {
            throw new PluginPackageVerificationException($"Plugin store pointer '{name}' is invalid.");
        }
        return document["revision"]?.GetValue<long>() ??
               throw new PluginPackageVerificationException($"Plugin store pointer '{name}' has no revision.");
    }

    private async ValueTask<long> ReadRequiredPointerAsync(
        string name,
        CancellationToken cancellationToken) =>
        await ReadPointerAsync(name, cancellationToken).ConfigureAwait(false) ??
        throw new InvalidOperationException($"Plugin store pointer '{name}' is not available.");

    private ValueTask WritePointerAsync(
        string name,
        long revision,
        CancellationToken cancellationToken) => AtomicWriteJsonAsync(
        PointerPath(name),
        new JsonObject
        {
            ["schema"] = PointerSchema,
            ["revision"] = revision,
            ["updatedAt"] = DateTimeOffset.UtcNow
        },
        cancellationToken);

    private async ValueTask<T> MutateAsync<T>(
        Func<CancellationToken, ValueTask<T>> operation,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_root);
            await using StoreLock storeLock = await StoreLock.AcquireAsync(_root, cancellationToken)
                .ConfigureAwait(false);
            return await operation(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<JsonObject> ReadObjectAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("Plugin store metadata was not found.", path);
        if (file.Length > MaximumMetadataBytes)
        {
            throw new PluginPackageVerificationException(
                $"Plugin store metadata exceeds {MaximumMetadataBytes} bytes: '{path}'.");
        }
        string json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonNode.Parse(json) as JsonObject ??
               throw new PluginPackageVerificationException($"Plugin store metadata is invalid: '{path}'.");
    }

    private static async ValueTask AtomicWriteJsonAsync(
        string path,
        JsonObject document,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static async ValueTask AtomicWriteTextAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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

    private static async ValueTask VerifyArchiveAsync(
        string archive,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(archive))
        {
            throw new FileNotFoundException("Installed plugin archive is missing.", archive);
        }
        string digestPath = ArchiveDigestPath(archive);
        if (!File.Exists(digestPath))
        {
            throw new PluginPackageVerificationException(
                $"Installed plugin archive digest is missing: '{digestPath}'.");
        }
        string expected = (await File.ReadAllTextAsync(digestPath, cancellationToken)
                .ConfigureAwait(false))
            .Trim();
        string actual = await ComputeFileSha256Async(archive, cancellationToken)
            .ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(expected),
                Convert.FromHexString(actual)))
        {
            throw new PluginPackageVerificationException(
                $"Installed plugin archive digest mismatch: '{archive}'.");
        }
    }

    private static async ValueTask<string> ComputeFileSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static string ArchiveDigestPath(string archive) => archive + ".sha256";

    private long NextRevision()
    {
        string profiles = Path.Combine(_root, "profiles");
        if (!Directory.Exists(profiles)) return 1;
        return Directory.EnumerateFiles(profiles, "*.json", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileNameWithoutExtension)
            .Select(static name => long.TryParse(name, out long value) ? value : 0)
            .DefaultIfEmpty()
            .Max() + 1;
    }

    private string ArchivePath(PluginId plugin, SemanticVersion version, ContentHash hash) =>
        Path.Combine(
            _root,
            "archives",
            plugin.Value,
            SafeVersion(version),
            hash.Value + ".zplugin");

    private string StagePath(PluginId plugin, SemanticVersion version, ContentHash hash) =>
        Path.Combine(_root, "stages", plugin.Value, SafeVersion(version), hash.Value);

    private string ProfilePath(long revision) =>
        Path.Combine(_root, "profiles", $"{revision:D12}.json");

    private string PointerPath(string name) => Path.Combine(_root, name + ".json");

    private static string SafeVersion(SemanticVersion version) => new(
        version.Value.Select(static character =>
            char.IsLetterOrDigit(character) || character is '.' or '-' or '_'
                ? character
                : '_').ToArray());

    private static string RequiredString(JsonObject document, string property) =>
        document[property]?.GetValue<string>() ??
        throw new PluginPackageVerificationException(
            $"Plugin store property '{property}' is required.");

    private sealed class StoreLock(FileStream stream) : IAsyncDisposable
    {
        public static async ValueTask<StoreLock> AcquireAsync(
            string root,
            CancellationToken cancellationToken)
        {
            string path = Path.Combine(root, ".store.lock");
            for (int attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    return new StoreLock(new FileStream(
                        path,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None));
                }
                catch (IOException) when (attempt < 100)
                {
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public ValueTask DisposeAsync()
        {
            stream.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
