using System.Reflection;
using System.Runtime.Loader;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public static class PluginAssemblySource
{
    public static PluginCandidateSource Create(
        PluginEntryId entryId,
        string assemblyPath,
        string entryType,
        IEnumerable<string>? sharedAssemblies = null)
    {
        string fullPath = Path.GetFullPath(assemblyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryType);
        string? mainAssemblyName = AssemblyName.GetAssemblyName(fullPath).Name;
        IEnumerable<string> defaultShared = AssemblyLoadContext.Default.Assemblies
            .Select(static assembly => assembly.GetName().Name)
            .OfType<string>()
            .Where(name => !string.Equals(name, mainAssemblyName, StringComparison.OrdinalIgnoreCase) &&
                           IsStableApiAssembly(name));
        IEnumerable<string> packagedFrameworkApis = Directory
            .EnumerateFiles(Path.GetDirectoryName(fullPath)!, "*.dll", SearchOption.TopDirectoryOnly)
            .Select(TryGetAssemblyName)
            .OfType<string>()
            .Where(name => !string.Equals(name, mainAssemblyName, StringComparison.OrdinalIgnoreCase) &&
                           IsStableApiAssembly(name));
        string[] shared = defaultShared
            .Concat(packagedFrameworkApis)
            .Concat(sharedAssemblies ?? [])
            .Append(typeof(IPlugin).Assembly.GetName().Name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new PluginCandidateSource(
            entryId,
            (owner, cancellationToken) => LoadAsync(fullPath, entryType, shared, owner, cancellationToken));
    }

    private static string? TryGetAssemblyName(string path)
    {
        try { return AssemblyName.GetAssemblyName(path).Name; }
        catch (BadImageFormatException) { return null; }
    }

    private static bool IsStableApiAssembly(string name) =>
        name is "ZFramework.Abstractions" or
            "ZFramework.Web" or
            "ZFramework.Observability" or
            "ZFramework.Postgres" or
            "Zui" or
            "Zui.Components" ||
        name.EndsWith(".Contracts", StringComparison.Ordinal);

    private static ValueTask<PluginInstance> LoadAsync(
        string assemblyPath,
        string entryType,
        IReadOnlyCollection<string> sharedAssemblies,
        PluginOwner owner,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(assemblyPath))
        {
            throw new FileNotFoundException("Plugin entry assembly was not found.", assemblyPath);
        }

        var loadContext = new CollectiblePluginLoadContext(assemblyPath, sharedAssemblies, owner);
        var weakReference = new WeakReference(loadContext, trackResurrection: false);
        try
        {
            Assembly assembly = loadContext.LoadManagedWithoutLock(assemblyPath);
            Type type = assembly.GetType(entryType, throwOnError: true, ignoreCase: false)!;
            if (!typeof(IPlugin).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
            {
                throw new InvalidOperationException(
                    $"Plugin entry type '{entryType}' must be a concrete {typeof(IPlugin).FullName}.");
            }

            if (Activator.CreateInstance(type) is not IPlugin plugin)
            {
                throw new InvalidOperationException(
                    $"Plugin entry type '{entryType}' requires a public parameterless constructor.");
            }

            return ValueTask.FromResult(
                new PluginInstance(
                    plugin,
                    new PluginLoadContextLifetime(loadContext),
                    weakReference));
        }
        catch
        {
            loadContext.Unload();
            throw;
        }
    }
}

internal sealed class CollectiblePluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    private readonly HashSet<string> _sharedAssemblies;

    public CollectiblePluginLoadContext(
        string mainAssemblyPath,
        IEnumerable<string> sharedAssemblies,
        PluginOwner owner)
        : base($"BlazorHyper.Plugin:{owner.EntryId.Value}:{owner.Generation.Value}:{owner.FiberId}",
            isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
        _sharedAssemblies = sharedAssemblies.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is not null && _sharedAssemblies.Contains(assemblyName.Name))
        {
            return null;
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
        return path is null ? nint.Zero : LoadUnmanagedDllFromPath(path);
    }
}

internal sealed class PluginLoadContextLifetime(AssemblyLoadContext loadContext) : IAsyncDisposable
{
    private AssemblyLoadContext? _loadContext = loadContext;

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _loadContext, null)?.Unload();
        return ValueTask.CompletedTask;
    }
}

public static class PluginUnloadAudit
{
    public static async ValueTask<PluginUnloadAuditResult> WaitForCollectionAsync(
        WeakReference reference,
        int attempts = 10,
        TimeSpan? delay = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (attempts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(attempts));
        }

        TimeSpan pause = delay ?? TimeSpan.FromMilliseconds(10);
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (!reference.IsAlive)
            {
                return new PluginUnloadAuditResult(true, attempt);
            }

            if (attempt != attempts)
            {
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
            }
        }

        return new PluginUnloadAuditResult(false, attempts);
    }
}

public sealed record PluginUnloadAuditResult(bool Collected, int Attempts);
