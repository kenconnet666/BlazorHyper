using System.Reflection;
using System.Security.Cryptography;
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
        if (assembly.Location.Length == 0)
        {
            throw new InvalidOperationException(
                $"In-process development plugin '{typeof(TPlugin)}' must have a physical assembly.");
        }

        ContentHash hash;
        using (FileStream stream = new(
                   assembly.Location,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.ReadWrite | FileShare.Delete))
        {
            hash = new ContentHash(Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        }
        PluginManifest manifest = GeneratedPluginManifestLoader.LoadAssembly(assembly, hash);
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
    PluginHostState state) : IHostedService
{
    private readonly PluginEntryId[] _configuredEntries = options.Registrations
        .Select(static item => item.Profile.EntryId)
        .OrderBy(static id => id.Value, StringComparer.Ordinal)
        .ToArray();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        state.Set(PluginHostStatus.Starting, generations.Current, _configuredEntries);
        try
        {
            PluginHostRegistration[] enabled = options.Registrations
                .Where(static item => item.Profile.Enabled)
                .ToArray();
            PluginApplyResult result = await generations.ApplyAsync(
                    enabled.Select(static item => item.Profile).ToArray(),
                    enabled.Select(static item => item.Source).ToArray(),
                    options.ApplyOptions,
                    cancellationToken)
                .ConfigureAwait(false);
            state.Set(PluginHostStatus.Active, result.Snapshot, _configuredEntries);
        }
        catch (Exception exception)
        {
            state.Set(PluginHostStatus.Faulted, generations.Current, _configuredEntries, exception);
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        state.Set(PluginHostStatus.Stopping, generations.Current, _configuredEntries);
        try
        {
            PluginApplyResult result = await generations.ApplyAsync(
                    [],
                    [],
                    options.ApplyOptions,
                    cancellationToken)
                .ConfigureAwait(false);
            state.Set(PluginHostStatus.Stopped, result.Snapshot, _configuredEntries);
        }
        catch (Exception exception)
        {
            state.Set(PluginHostStatus.Faulted, generations.Current, _configuredEntries, exception);
            throw;
        }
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
