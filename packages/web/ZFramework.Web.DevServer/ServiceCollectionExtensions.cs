using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web.DevServer;

public sealed class PluginDevelopmentOptions
{
    private readonly List<PluginDevelopmentDescriptor> _descriptors = [];

    public string StagingRoot { get; set; } =
        Path.Combine(Path.GetTempPath(), "blazorhyper-dev-stages");
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(150);
    public int EventCapacity { get; set; } = 100;
    public int UnloadAuditAttempts { get; set; } = 10;
    public IReadOnlyList<PluginDevelopmentDescriptor> Descriptors => _descriptors;

    public PluginDevelopmentOptions Add(
        PluginDevelopmentDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (_descriptors.Any(item => item.Template.EntryId == descriptor.Template.EntryId))
        {
            throw new InvalidOperationException(
                $"Development plugin '{descriptor.Template.EntryId}' is already registered.");
        }
        _descriptors.Add(descriptor);
        return this;
    }

    public PluginDevelopmentOptions AddProject<TPlugin>(
        string entryId,
        string projectPath,
        JsonObject? configuration = null,
        bool enabled = true,
        IReadOnlyList<string>? sharedAssemblies = null)
        where TPlugin : class, IPlugin
    {
        var id = new PluginEntryId(entryId);
        Assembly assembly = typeof(TPlugin).Assembly;
        PluginManifest manifest = GeneratedPluginManifestLoader.LoadAssembly(assembly);
        if (!string.Equals(manifest.EntryType, typeof(TPlugin).FullName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Generated plugin entry '{manifest.EntryType}' does not match '{typeof(TPlugin).FullName}'.");
        }
        var template = new PluginProfileEntry(
            id,
            manifest,
            enabled,
            configuration?.DeepClone() as JsonObject ?? new JsonObject());
        return Add(
            new PluginDevelopmentDescriptor(
                template,
                projectPath,
                manifest.EntryAssembly,
                manifest.EntryType,
                sharedAssemblies ?? []));
    }
}

public static class PluginDevelopmentServiceCollectionExtensions
{
    public static IServiceCollection AddZFrameworkDevelopment(
        this IServiceCollection services,
        Action<PluginDevelopmentOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new PluginDevelopmentOptions();
        configure(options);
        if (options.Descriptors.Count == 0)
        {
            throw new InvalidOperationException(
                "At least one development plugin project must be registered.");
        }
        if (options.Debounce < TimeSpan.Zero || options.Debounce > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.Debounce),
                "Development debounce must be between zero and thirty seconds.");
        }
        if (options.UnloadAuditAttempts is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.UnloadAuditAttempts),
                "Unload audit attempts must be between zero and one hundred.");
        }

        services.TryAddSingleton(options);
        services.TryAddSingleton<IReadOnlyList<PluginDevelopmentDescriptor>>(
            options.Descriptors.ToArray());
        services.TryAddSingleton<IPluginBuildRunner, DotNetPluginBuildRunner>();
        services.TryAddSingleton(provider => new PluginDevelopmentCoordinator(
            provider.GetRequiredService<PluginGenerationManager>(),
            provider.GetRequiredService<IPluginBuildRunner>(),
            options.StagingRoot,
            options.Descriptors,
            options.EventCapacity,
            new PluginApplyOptions(
                Development: true,
                DrainTimeout: TimeSpan.FromSeconds(5),
                ProbationPeriod: TimeSpan.Zero,
                UnloadAuditAttempts: options.UnloadAuditAttempts)));
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHostedService, PluginSourceWatcher>());
        return services;
    }
}
