using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public sealed class PluginHostOptions
{
    private readonly List<PluginHostRegistration> _registrations = [];

    public PluginApplyOptions ApplyOptions { get; set; } = PluginApplyOptions.DevelopmentDefault;
    public IReadOnlyList<PluginHostRegistration> Registrations => _registrations;
    internal PluginStore? Store { get; private set; }
    internal bool StoreProduction { get; private set; }
    internal bool RestoreLastKnownGood { get; private set; }

    public PluginHostOptions UseStore(
        string root,
        bool production = true,
        bool restoreLastKnownGood = true)
    {
        if (Store is not null)
        {
            throw new InvalidOperationException("A plugin store is already configured.");
        }
        Store = new PluginStore(root);
        StoreProduction = production;
        RestoreLastKnownGood = restoreLastKnownGood;
        return this;
    }

    public PluginHostOptions Add(
        PluginProfileEntry profile,
        PluginCandidateSource source)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(source);
        if (profile.EntryId != source.EntryId)
        {
            throw new ArgumentException(
                $"Profile entry '{profile.EntryId}' does not match source '{source.EntryId}'.",
                nameof(source));
        }
        if (_registrations.Any(item => item.Profile.EntryId == profile.EntryId))
        {
            throw new InvalidOperationException(
                $"Plugin host entry '{profile.EntryId}' is already registered.");
        }

        _registrations.Add(new PluginHostRegistration(profile, source));
        return this;
    }

    public PluginHostOptions AddInProcess<TPlugin>(
        string entryId,
        JsonObject? configuration = null,
        bool enabled = true)
        where TPlugin : class, IPlugin, new()
    {
        var id = new PluginEntryId(entryId);
        Assembly assembly = typeof(TPlugin).Assembly;
        PluginManifest manifest = GeneratedPluginManifestLoader.LoadAssembly(assembly);
        if (!string.Equals(
                manifest.EntryType,
                typeof(TPlugin).FullName,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Generated plugin entry '{manifest.EntryType}' does not match '{typeof(TPlugin).FullName}'.");
        }

        var profile = new PluginProfileEntry(
            id,
            manifest,
            enabled,
            configuration?.DeepClone() as JsonObject ?? new JsonObject());
        return Add(
            profile,
            PluginCandidateSource.FromFactory(id, static () => new TPlugin()));
    }
}

public sealed record PluginHostRegistration(
    PluginProfileEntry Profile,
    PluginCandidateSource Source);

public enum PluginHostStatus
{
    NotStarted,
    Starting,
    Active,
    Stopping,
    Stopped,
    Faulted
}

public sealed record PluginHostSnapshot(
    PluginHostStatus Status,
    long Revision,
    IReadOnlyList<PluginEntryId> Entries,
    DateTimeOffset CapturedAt,
    string? Failure);

public sealed record PluginHostHealthDocument(
    string Status,
    long Revision,
    IReadOnlyList<string> Entries,
    DateTimeOffset CapturedAt,
    string? Failure);

public sealed class PluginHostState
{
    private readonly Lock _gate = new();
    private PluginHostSnapshot _snapshot = new(
        PluginHostStatus.NotStarted,
        0,
        [],
        DateTimeOffset.UtcNow,
        null);

    public PluginHostSnapshot Snapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    internal void Set(
        PluginHostStatus status,
        PluginRuntimeSnapshot runtime,
        IReadOnlyList<PluginEntryId> entries,
        Exception? failure = null)
    {
        lock (_gate)
        {
            _snapshot = new PluginHostSnapshot(
                status,
                runtime.Revision,
                entries,
                DateTimeOffset.UtcNow,
                failure?.ToString());
        }
    }
}

internal sealed class PluginHostService(
    PluginGenerationManager generations,
    PluginHostOptions options,
    PluginHostState state) : IHostedService, IDisposable
{
    private IDisposable? _subscription;
    private PluginEntryId[] _configuredEntries = options.Registrations
        .Select(static item => item.Profile.EntryId)
        .OrderBy(static id => id.Value, StringComparer.Ordinal)
        .ToArray();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        state.Set(PluginHostStatus.Starting, generations.Current, _configuredEntries);
        try
        {
            var registrations = new List<PluginHostRegistration>(options.Registrations);
            if (options.Store is not null)
            {
                IReadOnlyList<PluginStoreRuntimeEntry> stored;
                try
                {
                    stored = await options.Store.LoadRuntimeEntriesAsync(
                        options.StoreProduction,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception activeFailure) when (options.RestoreLastKnownGood)
                {
                    try
                    {
                        await options.Store.RestoreLastKnownGoodAsync(cancellationToken)
                            .ConfigureAwait(false);
                        stored = await options.Store.LoadRuntimeEntriesAsync(
                            options.StoreProduction,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception rollbackFailure)
                    {
                        throw new AggregateException(
                            "Active plugin profile failed and last-known-good recovery was unsuccessful.",
                            activeFailure,
                            rollbackFailure);
                    }
                }
                registrations.AddRange(stored.Select(static item =>
                    new PluginHostRegistration(item.Profile, item.Source)));
            }
            PluginEntryId[] duplicates = registrations
                .GroupBy(static item => item.Profile.EntryId)
                .Where(static group => group.Count() > 1)
                .Select(static group => group.Key)
                .ToArray();
            if (duplicates.Length != 0)
            {
                throw new InvalidOperationException(
                    $"Plugin entries are registered more than once: {string.Join(", ", duplicates)}");
            }
            _configuredEntries = registrations
                .Select(static item => item.Profile.EntryId)
                .OrderBy(static id => id.Value, StringComparer.Ordinal)
                .ToArray();
            state.Set(PluginHostStatus.Starting, generations.Current, _configuredEntries);
            PluginHostRegistration[] enabled = registrations
                .Where(static item => item.Profile.Enabled)
                .ToArray();
            PluginApplyResult result = await generations.ApplyAsync(
                    enabled.Select(static item => item.Profile).ToArray(),
                    enabled.Select(static item => item.Source).ToArray(),
                    options.ApplyOptions,
                    cancellationToken)
                .ConfigureAwait(false);
            state.Set(PluginHostStatus.Active, result.Snapshot, _configuredEntries);
            _subscription = generations.Subscribe((snapshot, _) =>
            {
                state.Set(PluginHostStatus.Active, snapshot, _configuredEntries);
                return ValueTask.CompletedTask;
            });
        }
        catch (Exception exception)
        {
            state.Set(PluginHostStatus.Faulted, generations.Current, _configuredEntries, exception);
            throw;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        state.Set(PluginHostStatus.Stopping, generations.Current, _configuredEntries);
        state.Set(PluginHostStatus.Stopped, generations.Current, _configuredEntries);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
    }
}

public static class PluginHostServiceCollectionExtensions
{
    internal static IServiceCollection AddPluginHost(
        this IServiceCollection services,
        Action<PluginHostOptions>? configure)
    {
        var options = new PluginHostOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<PluginHostState>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHostedService, PluginHostService>());
        return services;
    }
}

public static class PluginHostEndpointExtensions
{
    public static IEndpointConventionBuilder MapPluginHostHealth(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/health/plugins")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapGet(pattern, (PluginHostState state) =>
        {
            PluginHostSnapshot snapshot = state.Snapshot();
            int statusCode = snapshot.Status == PluginHostStatus.Active
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable;
            return Results.Json(
                new PluginHostHealthDocument(
                    snapshot.Status.ToString(),
                    snapshot.Revision,
                    snapshot.Entries.Select(static entry => entry.Value).ToArray(),
                    snapshot.CapturedAt,
                    snapshot.Failure),
                statusCode: statusCode);
        });
    }
}
