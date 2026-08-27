using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.IO.Compression;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.TestPlugin.Contracts;

namespace ZFramework.Plugins.Tests;

public sealed class PluginPackageAndUnloadTests
{
    private static readonly SemanticVersion HostApi = new("0.1.0");

    [Fact]
    public async Task Plugin_store_installs_profiles_rolls_back_recovers_and_loads_runtime_source()
    {
        await using var temporary = new TemporaryDirectory();
        string package = Path.Combine(temporary.Path, "package");
        string archive = Path.Combine(temporary.Path, "fixture.zplugin");
        string storeRoot = Path.Combine(temporary.Path, "store");
        Directory.CreateDirectory(package);
        CopyDirectory(Path.GetDirectoryName(FixtureAssembly("V1"))!, package);
        ContentHash hash = await PluginPackageVerifier.ComputeContentHashAsync(
            package,
            TestContext.Current.CancellationToken);
        PluginManifest manifest = Manifest("1.0.0", hash);
        await PluginManifestJson.WriteAsync(
            Path.Combine(package, PluginManifestJson.FileName),
            manifest,
            TestContext.Current.CancellationToken);
        ZipFile.CreateFromDirectory(package, archive);
        var store = new PluginStore(storeRoot);

        InstalledPluginPackage installed = await store.InstallAsync(
            archive,
            "fixture",
            enable: true,
            development: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(manifest.ContentHash, installed.Manifest.ContentHash);
        PluginStoreProfile first = await store.ReadActiveProfileAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(1, first.Revision);
        Assert.True(Assert.Single(first.Entries).Enabled);
        IReadOnlyList<PluginStoreRuntimeEntry> runtime =
            await store.LoadRuntimeEntriesAsync(
                production: false,
                TestContext.Current.CancellationToken);
        PluginStoreRuntimeEntry runtimeEntry = Assert.Single(runtime);
        var owner = new PluginOwner(
            runtimeEntry.Profile.EntryId,
            new PluginGeneration(1),
            FiberId.New());
        PluginInstance instance = await runtimeEntry.Source.Load(
            owner,
            TestContext.Current.CancellationToken);
        if (instance.Lifetime is not null) await instance.Lifetime.DisposeAsync();

        PluginStoreProfile disabled = await store.SetEnabledAsync(
            "fixture",
            enabled: false,
            TestContext.Current.CancellationToken);
        Assert.Equal(2, disabled.Revision);
        Assert.False(Assert.Single(disabled.Entries).Enabled);
        PluginStoreProfile rolledBack = await store.RollbackAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(1, rolledBack.Revision);
        Assert.True(Assert.Single(rolledBack.Entries).Enabled);

        string orphan = Path.Combine(storeRoot, "orphan.tmp");
        await File.WriteAllTextAsync(
            orphan,
            "incomplete",
            TestContext.Current.CancellationToken);
        Assert.False((await store.DoctorAsync(
            production: false,
            TestContext.Current.CancellationToken)).Healthy);
        await store.RecoverAsync(TestContext.Current.CancellationToken);
        Assert.True((await store.DoctorAsync(
            production: false,
            TestContext.Current.CancellationToken)).Healthy);
        Assert.False(File.Exists(orphan));
    }

    [Fact]
    public async Task Directory_package_hash_and_ecdsa_signature_are_verified()
    {
        string assemblyPath = FixtureAssembly("V1");
        string packageRoot = Path.GetDirectoryName(assemblyPath)!;
        ContentHash hash = await PluginPackageVerifier.ComputeContentHashAsync(
            packageRoot,
            TestContext.Current.CancellationToken);
        PluginManifest unsigned = Manifest("1.0.0", hash) with
        {
            GeneratedSourceHash = hash
        };

        PluginPackageVerificationResult development =
            await PluginPackageVerifier.VerifyDirectoryAsync(
                packageRoot,
                unsigned,
                PluginPackagePolicy.Development,
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(hash, development.ContentHash);
        Assert.False(development.SignatureVerified);

        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        PluginManifest signed = PluginManifestSecurity.SignEcdsaP256(
            unsigned,
            "test-signer",
            key);
        var verifier = new EcdsaPluginSignatureVerifier(
            new Dictionary<string, byte[]>
            {
                ["test-signer"] = key.ExportSubjectPublicKeyInfo()
            });

        await Assert.ThrowsAsync<PluginPackageVerificationException>(
            () => PluginPackageVerifier.VerifyDirectoryAsync(
                    packageRoot,
                    signed,
                    PluginPackagePolicy.Production,
                    verifier,
                    TestContext.Current.CancellationToken)
                .AsTask());

        PluginPackagePolicy signaturePolicy = PluginPackagePolicy.Production with
        {
            RequireGeneratedManifest = false
        };
        PluginPackageVerificationResult production =
            await PluginPackageVerifier.VerifyDirectoryAsync(
                packageRoot,
                signed,
                signaturePolicy,
                verifier,
                TestContext.Current.CancellationToken);
        Assert.True(production.SignatureVerified);

        PluginManifest tamperedMetadata = signed with { EntryType = "Attacker.Plugin" };
        await Assert.ThrowsAsync<PluginPackageVerificationException>(
            () => PluginPackageVerifier.VerifyDirectoryAsync(
                    packageRoot,
                    tamperedMetadata,
                    signaturePolicy,
                    verifier,
                    TestContext.Current.CancellationToken)
                .AsTask());
    }

    [Fact]
    public async Task Package_verifier_rejects_hash_tampering_and_native_payloads()
    {
        await using var temporary = new TemporaryDirectory();
        string fixtureRoot = Path.GetDirectoryName(FixtureAssembly("V1"))!;
        CopyDirectory(fixtureRoot, temporary.Path);

        ContentHash original = await PluginPackageVerifier.ComputeContentHashAsync(
            temporary.Path,
            TestContext.Current.CancellationToken);
        await File.AppendAllTextAsync(
            Path.Combine(temporary.Path, "tamper.txt"),
            "changed",
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<PluginPackageVerificationException>(
            () => PluginPackageVerifier.VerifyDirectoryAsync(
                    temporary.Path,
                    Manifest("1.0.0", original),
                    PluginPackagePolicy.Development,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());

        await File.WriteAllTextAsync(
            Path.Combine(temporary.Path, "native.dll"),
            "not a managed PE",
            TestContext.Current.CancellationToken);
        ContentHash nativeHash = await PluginPackageVerifier.ComputeContentHashAsync(
            temporary.Path,
            TestContext.Current.CancellationToken);
        PluginPackagePolicy nativeRejected = PluginPackagePolicy.Production with
        {
            RequireSignature = false,
            RequireGeneratedManifest = false
        };
        await Assert.ThrowsAsync<PluginPackageVerificationException>(
            () => PluginPackageVerifier.VerifyDirectoryAsync(
                    temporary.Path,
                    Manifest("1.0.1", nativeHash),
                    nativeRejected,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());
    }

    [Fact]
    public async Task Archive_stager_rejects_path_traversal_and_extracts_valid_archive()
    {
        await using var temporary = new TemporaryDirectory();
        string malicious = System.IO.Path.Combine(temporary.Path, "malicious.zplugin");
        await using (FileStream stream = File.Create(malicious))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
        {
            ZipArchiveEntry entry = archive.CreateEntry("../escape.txt");
            await using StreamWriter writer = new(entry.Open());
            await writer.WriteAsync("escape".AsMemory(), TestContext.Current.CancellationToken);
        }

        await Assert.ThrowsAsync<PluginPackageVerificationException>(
            () => PluginArchiveStager.StageAsync(
                    malicious,
                    System.IO.Path.Combine(temporary.Path, "stage"),
                    new PluginEntryId("fixture"),
                    new PluginGeneration(1),
                    PluginPackagePolicy.Development,
                    TestContext.Current.CancellationToken)
                .AsTask());
        Assert.False(File.Exists(System.IO.Path.Combine(temporary.Path, "escape.txt")));

        string valid = System.IO.Path.Combine(temporary.Path, "valid.zplugin");
        await using (FileStream stream = File.Create(valid))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
        {
            ZipArchiveEntry entry = archive.CreateEntry("assets/readme.txt");
            await using StreamWriter writer = new(entry.Open());
            await writer.WriteAsync("valid".AsMemory(), TestContext.Current.CancellationToken);
        }

        PluginStagedDirectory staged = await PluginArchiveStager.StageAsync(
            valid,
            System.IO.Path.Combine(temporary.Path, "stage"),
            new PluginEntryId("fixture"),
            new PluginGeneration(2),
            PluginPackagePolicy.Development,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            "valid",
            await File.ReadAllTextAsync(
                System.IO.Path.Combine(staged.Path, "assets", "readme.txt"),
                TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<PluginPackageVerificationException>(
            () => PluginArchiveStager.StageAsync(
                    valid,
                    System.IO.Path.Combine(temporary.Path, "limited-stage"),
                    new PluginEntryId("fixture"),
                    new PluginGeneration(3),
                    PluginPackagePolicy.Development with { MaximumExpandedBytes = 4 },
                    TestContext.Current.CancellationToken)
                .AsTask());
    }

    [Fact]
    public async Task Collectible_fixture_swap_loads_shared_contract_from_default_context()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        WeakReference retired = await ActivateAndSwapFixtureAsync(
            manager,
            TestContext.Current.CancellationToken);

        PluginUnloadAuditResult audit = await PluginUnloadAudit.WaitForCollectionAsync(
            retired,
            attempts: 20,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(audit.Collected, "The retired fixture AssemblyLoadContext was still alive.");

        using PluginCapabilityLease<ITestPluginService>? service = manager.Current.Acquire(
            TestPluginCapabilities.Service,
            PluginLeaseKind.ApiRequest);
        Assert.NotNull(service);
        Assert.Equal("v2", service.Value.Version);
    }

    [Fact]
    public async Task One_thousand_generation_swaps_release_every_retired_load_context()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        IReadOnlyList<WeakReference> retired = await RunReloadStressAsync(
            manager,
            reloads: 1_000,
            TestContext.Current.CancellationToken);

        for (int attempt = 0; attempt < 20 && retired.Any(static reference => reference.IsAlive); attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(999, retired.Count);
        Assert.DoesNotContain(retired, static reference => reference.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async ValueTask<WeakReference> ActivateAndSwapFixtureAsync(
        PluginGenerationManager manager,
        CancellationToken cancellationToken)
    {
        PluginProfileEntry v1 = Entry("1.0.0", '1');
        await manager.ApplyAsync(
            [v1],
            [Source(v1, FixtureAssembly("V1"))],
            cancellationToken: cancellationToken);
        WeakReference retired = manager.Current.Fibers[v1.EntryId].UnloadReference!;

        PluginProfileEntry v2 = Entry("2.0.0", '2');
        PluginApplyResult swapped = await manager.ApplyAsync(
            [v2],
            [Source(v2, FixtureAssembly("V2"))],
            new PluginApplyOptions(
                Development: true,
                DrainTimeout: TimeSpan.FromSeconds(5),
                ProbationPeriod: TimeSpan.Zero,
                UnloadAuditAttempts: 20),
            cancellationToken);
        Assert.Empty(swapped.RetirementFailures);
        return retired;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async ValueTask<IReadOnlyList<WeakReference>> RunReloadStressAsync(
        PluginGenerationManager manager,
        int reloads,
        CancellationToken cancellationToken)
    {
        var retired = new List<WeakReference>(reloads - 1);
        for (int index = 0; index < reloads; index++)
        {
            if (manager.Current.Fibers.TryGetValue(new PluginEntryId("fixture"), out PluginFiber? current))
            {
                retired.Add(current.UnloadReference!);
            }

            bool v1 = index % 2 == 0;
            PluginProfileEntry entry = Entry($"1.0.{index}", v1 ? '1' : '2');
            await manager.ApplyAsync(
                [entry],
                [Source(entry, FixtureAssembly(v1 ? "V1" : "V2"))],
                cancellationToken: cancellationToken);
        }

        return retired;
    }

    private static PluginCandidateSource Source(PluginProfileEntry entry, string assemblyPath) =>
        PluginAssemblySource.Create(
            entry.EntryId,
            assemblyPath,
            "ZFramework.TestPlugin.TestPlugin",
            [typeof(ITestPluginService).Assembly.GetName().Name!]);

    private static PluginProfileEntry Entry(string version, char hashSeed)
    {
        PluginManifest manifest = Manifest(
            version,
            new ContentHash(new string(hashSeed, 64)));
        return new PluginProfileEntry(
            new PluginEntryId("fixture"),
            manifest,
            true,
            []);
    }

    private static PluginManifest Manifest(string version, ContentHash hash) => new(
        new PluginId("z.test.fixture"),
        new SemanticVersion(version),
        new SemanticVersionRange("[0.1.0,0.2.0)"),
        "ZFramework.TestPlugin.dll",
        "ZFramework.TestPlugin.TestPlugin",
        PluginGrade.LivePlugin,
        [],
        [
            new CapabilityDeclaration(
                TestPluginCapabilities.Service.Id,
                typeof(ITestPluginService).Assembly.GetName().Name!,
                typeof(ITestPluginService).FullName!)
        ],
        [],
        hash);

    private static string FixtureAssembly(string version)
    {
        string root = FindRepositoryRoot();
        string path = Path.Combine(
            root,
            "tests",
            "plugin-fixtures",
            $"ZFramework.TestPlugin.{version}",
            "bin",
            "Release",
            "net11.0",
            "ZFramework.TestPlugin.dll");
        return File.Exists(path)
            ? path
            : throw new FileNotFoundException("Fixture plugin was not built.", path);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorHyper.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ??
               throw new DirectoryNotFoundException("Could not locate the repository root.");
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: false);
        }
    }

    private sealed class TemporaryDirectory : IAsyncDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"blazorhyper-plugin-test-{Guid.NewGuid():n}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }
}
