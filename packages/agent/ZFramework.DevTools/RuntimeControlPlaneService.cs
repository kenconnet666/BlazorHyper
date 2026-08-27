using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ZFramework.Abstractions;
using ZFramework.Observability;
using ZFramework.Plugins;
using ZFramework.Web;
using ZFramework.Web.DevServer;
using Zui.Behaviors;
using Zui.Blazor;

namespace ZFramework.DevTools;

public static class RuntimeControlPlaneServiceCollectionExtensions
{
    public static IServiceCollection AddBlazorHyperRuntimeDiagnostics(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddZFrameworkObservability();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHostedService, RuntimeControlPlaneService>());
        return services;
    }
}

internal sealed class RuntimeControlPlaneService(
    SystemControlPlaneRegistry registry,
    PluginGenerationManager generations,
    PluginHostState host,
    ZuiDiagnosticsRegistry zui,
    ZBehaviorRegistry behaviors,
    IServiceProvider services) : IHostedService, IDisposable
{
    private readonly List<IDisposable> _registrations = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _registrations.Add(RegisterObservation(
            "system.runtime",
            "Host, plugin graph, fibers, effects and leases",
            _ => RuntimeSnapshot(generations.Current, host.Snapshot())));
        _registrations.Add(RegisterObservation(
            "system.routes",
            "Plugin routes, navigation and permissions",
            _ => RouteSnapshot(generations.Current)));
        _registrations.Add(RegisterObservation(
            "system.zui",
            "Active Zui sessions, runtime CSS, reactivity and behaviors",
            _ => ZuiSnapshot(zui.Snapshot(), behaviors.Snapshot())));

        PluginDevelopmentCoordinator? development =
            services.GetService<PluginDevelopmentCoordinator>();
        if (development is not null)
        {
            _registrations.Add(RegisterObservation(
                "system.reload",
                "Development plugin builds and reload timeline",
                _ => ReloadSnapshot(development.Snapshot())));
            _registrations.Add(RegisterAction(
                new ActionDescriptor(
                    new ControlPlaneId("system.plugin.reload"),
                    "Reload development plugins",
                    "1",
                    ActionRisk.Reversible,
                    new HashSet<string> { "plugins.manage" },
                    RequiresApproval: true,
                    SupportsDryRun: true,
                    TimeSpan.FromMinutes(2),
                    "development.reload"),
                async (request, context) =>
                {
                    PluginEntryId[] entries = ParseEntries(
                        request,
                        development.Snapshot().Entries);
                    if (context.DryRun)
                    {
                        return new JsonObject
                        {
                            ["dryRun"] = true,
                            ["entries"] = new JsonArray(
                                entries.Select(static entry => (JsonNode)entry.Value).ToArray())
                        };
                    }

                    DevelopmentReloadEvent result = await development.ReloadAsync(
                        entries,
                        context.CancellationToken).ConfigureAwait(false);
                    return ReloadEvent(result);
                }));
        }

        _registrations.Add(RegisterAction(
            new ActionDescriptor(
                new ControlPlaneId("system.reactive.flush"),
                "Flush pending reactive work",
                "1",
                ActionRisk.Stateful,
                new HashSet<string> { "write" },
                RequiresApproval: false,
                SupportsDryRun: true,
                TimeSpan.FromSeconds(10),
                "runtime.reactive"),
            async (_, context) =>
            {
                if (!context.DryRun)
                {
                    await zui.FlushAllAsync(context.CancellationToken).ConfigureAwait(false);
                }
                return new JsonObject
                {
                    ["dryRun"] = context.DryRun,
                    ["sessions"] = zui.Snapshot().Sessions.Count
                };
            }));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    private IDisposable RegisterObservation(
        string id,
        string title,
        Func<JsonNode?, JsonNode?> read) => registry.RegisterObservation(
        new ObservationRegistration(
            new ObservationDescriptor(
                new ControlPlaneId(id),
                title,
                "1",
                DataClassification.Internal,
                TimeSpan.FromSeconds(10),
                512 * 1024,
                "read"),
            (request, _) => ValueTask.FromResult(read(request))));

    private IDisposable RegisterAction(
        ActionDescriptor descriptor,
        Func<JsonNode?, ActionContext, ValueTask<JsonNode?>> execute) =>
        registry.RegisterAction(new ActionRegistration(descriptor, execute));

    private static JsonObject RuntimeSnapshot(
        PluginRuntimeSnapshot runtime,
        PluginHostSnapshot host)
    {
        var plugins = new JsonArray(runtime.Fibers.Values
            .OrderBy(static fiber => fiber.Entry.EntryId.Value, StringComparer.Ordinal)
            .Select(fiber =>
            {
                PluginFiberSnapshot snapshot = fiber.Snapshot();
                return (JsonNode)new JsonObject
                {
                    ["entryId"] = fiber.Entry.EntryId.Value,
                    ["pluginId"] = fiber.Entry.Manifest.Id.Value,
                    ["version"] = fiber.Entry.Manifest.Version.Value,
                    ["generation"] = fiber.Owner.Generation.Value,
                    ["fiberId"] = fiber.Owner.FiberId.ToString(),
                    ["state"] = fiber.State.ToString(),
                    ["effects"] = snapshot.Effects.Effects.Count,
                    ["leases"] = snapshot.Leases.Active.Count,
                    ["pending"] = new JsonArray(snapshot.PendingReasons
                        .Select(reason => (JsonNode)new JsonObject
                        {
                            ["code"] = reason.Code,
                            ["message"] = reason.Message
                        }).ToArray()),
                    ["failure"] = snapshot.LastFailure
                };
            }).ToArray());
        var edges = new JsonArray(runtime.Graph.Edges.Select(edge => (JsonNode)new JsonObject
        {
            ["provider"] = edge.Provider.Value,
            ["consumer"] = edge.Consumer.Value,
            ["required"] = edge.IsRequired,
            ["reloadDependency"] = edge.IsReloadDependency,
            ["reason"] = edge.Reason
        }).ToArray());
        return new JsonObject
        {
            ["hostStatus"] = host.Status.ToString(),
            ["revision"] = runtime.Revision,
            ["capturedAt"] = runtime.CapturedAt,
            ["plugins"] = plugins,
            ["edges"] = edges,
            ["capabilities"] = new JsonArray(runtime.Capabilities.Ids
                .OrderBy(static id => id.ToString(), StringComparer.Ordinal)
                .Select(static id => (JsonNode)id.ToString())
                .ToArray())
        };
    }

    private static JsonObject RouteSnapshot(PluginRuntimeSnapshot runtime) => new()
    {
        ["revision"] = runtime.Revision,
        ["pages"] = new JsonArray(runtime.Contributions
            .Get<PluginPageRegistration>(PluginPageContributions.Catalog)
            .OrderBy(static item => item.Value.Descriptor.Pattern.Pattern, StringComparer.Ordinal)
            .Select(item => (JsonNode)new JsonObject
            {
                ["id"] = item.Value.Descriptor.Id.Value,
                ["pattern"] = item.Value.Descriptor.Pattern.Pattern,
                ["title"] = item.Value.Descriptor.Title,
                ["owner"] = item.Owner.ToString(),
                ["permissions"] = new JsonArray(item.Value.Descriptor.RequiredPermissions
                    .Select(static permission => (JsonNode)permission.Value).ToArray())
            }).ToArray()),
        ["navigation"] = new JsonArray(runtime.Contributions
            .Get<PluginNavigationItem>(PluginShellContributions.Navigation)
            .OrderBy(static item => item.Value.Order)
            .Select(item => (JsonNode)new JsonObject
            {
                ["id"] = item.Value.Id.Value,
                ["label"] = item.Value.Label,
                ["path"] = item.Value.Path,
                ["order"] = item.Value.Order,
                ["owner"] = item.Owner.ToString()
            }).ToArray()),
        ["permissions"] = new JsonArray(runtime.Contributions
            .Get<PermissionDescriptor>(PluginShellContributions.Permissions)
            .OrderBy(static item => item.Value.Id.Value, StringComparer.Ordinal)
            .Select(item => (JsonNode)new JsonObject
            {
                ["id"] = item.Value.Id.Value,
                ["displayName"] = item.Value.DisplayName,
                ["owner"] = item.Owner.ToString()
            }).ToArray())
    };

    private static JsonObject ZuiSnapshot(
        ZuiDiagnosticsSnapshot diagnostics,
        IReadOnlyList<ZBehaviorDescriptor> behaviorDescriptors) => new()
    {
        ["capturedAt"] = diagnostics.CapturedAt,
        ["sessions"] = new JsonArray(diagnostics.Sessions.Select(session => (JsonNode)new JsonObject
        {
            ["sessionId"] = session.SessionId,
            ["createdAt"] = session.CreatedAt,
            ["css"] = new JsonObject
            {
                ["templates"] = session.Css.Templates.Count,
                ["callsites"] = session.Css.CallsiteCount,
                ["leases"] = session.Css.LeaseCount,
                ["unsafeTemplates"] = session.Css.UnsafeTemplateCount,
                ["entries"] = new JsonArray(session.Css.Templates.Select(template =>
                    (JsonNode)new JsonObject
                    {
                        ["hash"] = template.StructuralHash,
                        ["className"] = template.ClassName,
                        ["scope"] = template.Owner.Scope,
                        ["callsite"] = template.Owner.Callsite,
                        ["pluginEntry"] = template.Owner.PluginEntry,
                        ["pluginGeneration"] = template.Owner.PluginGeneration,
                        ["page"] = template.Owner.Page,
                        ["references"] = template.ReferenceCount,
                        ["dynamicSlots"] = template.DynamicSlotCount,
                        ["unsafe"] = template.ContainsUnsafe,
                        ["layer"] = template.Layer.ToString(),
                        ["csp"] = template.CspMode.ToString()
                    }).ToArray())
            },
            ["reactive"] = new JsonObject
            {
                ["pending"] = session.Reactive.PendingCount,
                ["lastError"] = session.Reactive.LastDispatchError,
                ["reactions"] = new JsonArray(session.Reactive.Reactions.Select(reaction =>
                    (JsonNode)new JsonObject
                    {
                        ["id"] = reaction.Id.ToString("n"),
                        ["name"] = reaction.Name,
                        ["owner"] = reaction.Owner,
                        ["dirty"] = reaction.IsDirty,
                        ["dependencies"] = new JsonArray(reaction.Dependencies.Select(dependency =>
                            (JsonNode)new JsonObject
                            {
                                ["property"] = dependency.Property,
                                ["version"] = dependency.Version
                            }).ToArray())
                    }).ToArray())
            }
        }).ToArray()),
        ["behaviors"] = new JsonArray(behaviorDescriptors.Select(descriptor => (JsonNode)new JsonObject
        {
            ["id"] = descriptor.Id,
            ["module"] = descriptor.ModulePath,
            ["export"] = descriptor.ExportName,
            ["revision"] = descriptor.Revision,
            ["owner"] = descriptor.Owner
        }).ToArray())
    };

    private static JsonObject ReloadSnapshot(PluginDevelopmentSnapshot snapshot) => new()
    {
        ["revision"] = snapshot.ActiveRevision,
        ["entries"] = new JsonArray(
            snapshot.Entries.Select(static entry => (JsonNode)entry.Value).ToArray()),
        ["events"] = new JsonArray(
            snapshot.RecentEvents.Select(ReloadEvent).Cast<JsonNode>().ToArray())
    };

    private static JsonObject ReloadEvent(DevelopmentReloadEvent result) => new()
    {
        ["operationId"] = result.OperationId.ToString("n"),
        ["startedAt"] = result.StartedAt,
        ["completedAt"] = result.CompletedAt,
        ["status"] = result.Status.ToString(),
        ["revision"] = result.ActiveRevision,
        ["requested"] = new JsonArray(
            result.Requested.Select(static entry => (JsonNode)entry.Value).ToArray()),
        ["affected"] = new JsonArray(
            result.Affected.Select(static entry => (JsonNode)entry.Value).ToArray()),
        ["failure"] = result.Failure
    };

    private static PluginEntryId[] ParseEntries(
        JsonNode? request,
        IReadOnlyList<PluginEntryId> defaults)
    {
        JsonArray? values = (request as JsonObject)?["entries"] as JsonArray;
        if (values is null || values.Count == 0)
        {
            return defaults.ToArray();
        }
        return values
            .Select(value => new PluginEntryId(
                value?.GetValue<string>() ??
                throw new ArgumentException("Reload entries must be strings.", nameof(request))))
            .Distinct()
            .ToArray();
    }

    public void Dispose()
    {
        for (int index = _registrations.Count - 1; index >= 0; index--)
        {
            _registrations[index].Dispose();
        }
        _registrations.Clear();
    }
}
