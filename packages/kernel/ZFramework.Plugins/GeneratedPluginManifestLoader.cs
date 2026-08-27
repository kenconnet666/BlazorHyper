using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public static class GeneratedPluginManifestLoader
{
    public const string CatalogTypeName = "ZFramework.Generated.PluginManifestCatalog";

    public static PluginManifest LoadAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (assembly.Location.Length == 0)
        {
            throw new PluginPackageVerificationException(
                $"Assembly '{assembly.GetName().Name}' has no physical file for content hashing.");
        }
        using FileStream stream = new(
            assembly.Location,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var hash = new ContentHash(
            Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        return LoadAssembly(assembly, hash);
    }

    public static PluginManifest LoadAssembly(Assembly assembly, ContentHash contentHash)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        string displayName = assembly.Location.Length == 0
            ? assembly.GetName().Name ?? "in-memory assembly"
            : assembly.Location;
        return CreateManifest(assembly, displayName, assembly.ManifestModule.Name, contentHash) ??
               throw new PluginPackageVerificationException(
                   $"No generated '{CatalogTypeName}' was found in '{displayName}'.");
    }

    public static PluginManifest LoadDirectory(string packageRoot, ContentHash contentHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var results = new List<PluginManifest>();
        foreach (string assemblyPath in Directory.EnumerateFiles(root, "*.dll", SearchOption.TopDirectoryOnly)
                     .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase))
        {
            PluginManifest? manifest = TryLoad(assemblyPath, contentHash);
            if (manifest is not null) results.Add(manifest);
        }

        return results.Count switch
        {
            1 => results[0],
            0 => throw new PluginPackageVerificationException(
                $"No generated '{CatalogTypeName}' was found in '{root}'."),
            _ => throw new PluginPackageVerificationException(
                $"Package contains {results.Count} generated plugin manifest catalogs.")
        };
    }

    public static void VerifyFresh(PluginManifest manifest, PluginManifest generated)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(generated);
        const string algorithm = "BLAZORHYPER-FRESHNESS-V1";
        const string signer = "generated-catalog";
        byte[] actual = PluginManifestSecurity.ComputeSigningHash(
            manifest with { Signature = null },
            algorithm,
            signer);
        byte[] expected = PluginManifestSecurity.ComputeSigningHash(
            generated with { Signature = null },
            algorithm,
            signer);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            throw new PluginPackageVerificationException(
                "plugin.manifest.json does not match the generated catalog or source fingerprint.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PluginManifest? TryLoad(string assemblyPath, ContentHash contentHash)
    {
        var loadContext = new ManifestLoadContext(assemblyPath);
        try
        {
            Assembly assembly;
            try { assembly = loadContext.LoadManagedWithoutLock(Path.GetFullPath(assemblyPath)); }
            catch (BadImageFormatException) { return null; }
            return CreateManifest(
                assembly,
                assemblyPath,
                Path.GetFileName(assemblyPath),
                contentHash);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw new PluginPackageVerificationException(
                $"Generated plugin manifest failed in '{assemblyPath}'.",
                exception.InnerException);
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static PluginManifest? CreateManifest(
        Assembly assembly,
        string displayName,
        string expectedEntryAssembly,
        ContentHash contentHash)
    {
        Type? catalog = assembly.GetType(CatalogTypeName, throwOnError: false, ignoreCase: false);
        if (catalog is null) return null;
        MethodInfo method = catalog.GetMethod(
            "Create",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            [typeof(ContentHash), typeof(PluginPackageSignature)],
            modifiers: null) ?? throw new PluginPackageVerificationException(
            $"Generated catalog in '{displayName}' has an incompatible Create method.");
        object? value;
        try
        {
            value = method.Invoke(null, [contentHash, null]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw new PluginPackageVerificationException(
                $"Generated plugin manifest failed in '{displayName}'.",
                exception.InnerException);
        }
        if (value is not PluginManifest manifest)
        {
            throw new PluginPackageVerificationException(
                $"Generated catalog in '{displayName}' returned an invalid manifest.");
        }
        if (!string.Equals(
                expectedEntryAssembly,
                manifest.EntryAssembly,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new PluginPackageVerificationException(
                $"Generated entry assembly '{manifest.EntryAssembly}' does not match '{expectedEntryAssembly}'.");
        }
        return manifest;
    }

    private sealed class ManifestLoadContext(string componentAssemblyPath)
        : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(componentAssemblyPath);
        private static readonly string AbstractionsAssembly = typeof(PluginManifest).Assembly.GetName().Name!;

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (string.Equals(assemblyName.Name, AbstractionsAssembly, StringComparison.Ordinal))
            {
                return typeof(PluginManifest).Assembly;
            }
            string? path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadManagedWithoutLock(path);
        }

        public Assembly LoadManagedWithoutLock(string path)
        {
            using FileStream stream = new(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return LoadFromStream(stream);
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? 0 : LoadUnmanagedDllFromPath(path);
        }
    }
}
