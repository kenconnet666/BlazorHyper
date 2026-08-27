using System.Security.Cryptography;
using System.Text;
using ZFramework.Abstractions;
using ZFramework.Plugins;
using ZFramework.Web;
using Zui.Blazor;

namespace BlazorHyper.Performance;

internal static class RuntimePerformanceScenarios
{
    private static readonly SemanticVersion HostApi = new("0.1.0");

    public static async ValueTask<IReadOnlyList<PerformanceMetric>> RunAsync() =>
        [
            await ConcurrentCircuitReloadsAsync().ConfigureAwait(false),
            await LargeCapabilityGraphAsync().ConfigureAwait(false),
            await LargeRouteTableAsync().ConfigureAwait(false)
        ];

    private static async ValueTask<PerformanceMetric> ConcurrentCircuitReloadsAsync()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry initial = Entry("reload", 0);
        await manager.ApplyAsync([initial], [Source(initial, static () => new EmptyPlugin())]);
        const int circuitCount = 100;
        PluginGenerationLease?[] leases = new PluginGenerationLease?[circuitCount];
        IDisposable[] subscriptions = new IDisposable[circuitCount];
        PluginEntryId entryId = initial.EntryId;
        for (int index = 0; index < circuitCount; index++)
        {
            int circuit = index;
            leases[circuit] = manager.Current.Fibers[entryId].Leases.Acquire(
                PluginLeaseKind.UiSession,
                $"performance-circuit-{circuit}");
            subscriptions[circuit] = manager.Subscribe((snapshot, _) =>
            {
                leases[circuit]?.Dispose();
                leases[circuit] = snapshot.Fibers[entryId].Leases.Acquire(
                    PluginLeaseKind.UiSession,
                    $"performance-circuit-{circuit}");
                return ValueTask.CompletedTask;
            });
        }

        try
        {
            return await Program.MeasureAsync(
                "plugin_reload_100x100_circuits",
                "100 plugin generation swaps acknowledged by 100 circuit subscribers",
                10_000,
                async () =>
                {
                    for (int revision = 1; revision <= 100; revision++)
                    {
                        PluginProfileEntry next = Entry("reload", revision);
                        PluginApplyResult result = await manager.ApplyAsync(
                                [next],
                                [Source(next, static () => new EmptyPlugin())],
                                new PluginApplyOptions(
                                    Development: true,
                                    DrainTimeout: TimeSpan.FromSeconds(10),
                                    ProbationPeriod: TimeSpan.Zero))
                            .ConfigureAwait(false);
                        Program.Require(result.RetirementFailures.Count == 0, "A reload failed retirement.");
                    }

                    PluginRuntimeSnapshot snapshot = manager.Current;
                    Program.Require(snapshot.Revision == 101, "Unexpected final plugin revision.");
                    Program.Require(
                        snapshot.Fibers[entryId].Leases.Snapshot().Active.Count == circuitCount,
                        "Circuit leases were not transferred to the active generation.");
                    return Facts(
                        ("reloads", 100),
                        ("circuits", circuitCount),
                        ("finalRevision", snapshot.Revision),
                        ("activeLeases", snapshot.Fibers[entryId].Leases.Snapshot().Active.Count));
                }).ConfigureAwait(false);
        }
        finally
        {
            foreach (PluginGenerationLease? lease in leases) lease?.Dispose();
            foreach (IDisposable subscription in subscriptions) subscription.Dispose();
        }
    }

    private static ValueTask<PerformanceMetric> LargeCapabilityGraphAsync()
    {
        const int nodeCount = 1_000;
        PluginProfileEntry[] profile = Enumerable.Range(0, nodeCount)
            .Select(GraphEntry)
            .ToArray();
        return Program.MeasureAsync(
            "capability_graph_1000",
            "resolve a 1,000-node required capability chain",
            nodeCount,
            () =>
            {
                PluginDependencyGraph graph = PluginDependencyGraph.Resolve(
                    profile,
                    HostApi,
                    development: false);
                Program.Require(graph.Nodes.Count == nodeCount, "Capability graph lost nodes.");
                Program.Require(graph.Edges.Count == nodeCount - 1, "Capability graph lost edges.");
                Program.Require(graph.ActivationOrder.Count == nodeCount, "Capability graph activation is incomplete.");
                Program.Require(graph.Pending.Count == 0, "Capability graph unexpectedly contains pending nodes.");
                return ValueTask.FromResult(Facts(
                    ("nodes", graph.Nodes.Count),
                    ("edges", graph.Edges.Count),
                    ("activationOrder", graph.ActivationOrder.Count),
                    ("pending", graph.Pending.Count)));
            });
    }

    private static async ValueTask<PerformanceMetric> LargeRouteTableAsync()
    {
        const int routeCount = 1_000;
        PluginProfileEntry[] profile = Enumerable.Range(0, routeCount)
            .Select(index => Entry($"route-{index}", 0))
            .ToArray();
        PluginCandidateSource[] sources = profile
            .Select((entry, index) => Source(entry, () => new RoutePlugin(index)))
            .ToArray();
        await using var manager = new PluginGenerationManager(HostApi);
        return await Program.MeasureAsync(
            "route_table_1000",
            "activate and index 1,000 plugin routes, then match every route",
            routeCount,
            async () =>
            {
                await manager.ApplyAsync(profile, sources).ConfigureAwait(false);
                PluginRouteTable routes = PluginRouteTable.Build(manager.Current);
                for (int index = 0; index < routeCount; index++)
                {
                    Program.Require(routes.Match($"/performance/{index}") is not null, "A route lookup failed.");
                }

                return Facts(
                    ("routes", routeCount),
                    ("fibers", manager.Current.Fibers.Count),
                    ("revision", manager.Current.Revision));
            }).ConfigureAwait(false);
    }

    private static PluginProfileEntry GraphEntry(int index)
    {
        CapabilityId provided = new("blazorhyper.performance", $"cap-{index}");
        IReadOnlyList<CapabilityRequirement> required = index == 0
            ? []
            : [new CapabilityRequirement(
                new CapabilityId("blazorhyper.performance", $"cap-{index - 1}"),
                CapabilityRequirementKind.Required)];
        string id = $"graph-{index}";
        return new PluginProfileEntry(
            new PluginEntryId(id),
            new PluginManifest(
                new PluginId($"z.performance.{id}"),
                new SemanticVersion("1.0.0"),
                new SemanticVersionRange("[0.1.0,0.2.0)"),
                $"{id}.dll",
                $"Performance.{id}.Plugin",
                PluginGrade.LivePlugin,
                [],
                [new CapabilityDeclaration(provided, "BlazorHyper.Performance", "System.Object")],
                required,
                Hash(id)),
            true,
            []);
    }

    private static PluginProfileEntry Entry(string id, int revision)
    {
        string version = $"1.0.{revision}";
        return new PluginProfileEntry(
            new PluginEntryId(id),
            new PluginManifest(
                new PluginId($"z.performance.{id}"),
                new SemanticVersion(version),
                new SemanticVersionRange("[0.1.0,0.2.0)"),
                $"{id}.dll",
                $"Performance.{id}.Plugin",
                PluginGrade.LivePlugin,
                [],
                [],
                [],
                Hash($"{id}:{version}")),
            true,
            []);
    }

    private static ContentHash Hash(string value) => new(
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant());

    private static PluginCandidateSource Source(PluginProfileEntry entry, Func<IPlugin> factory) =>
        PluginCandidateSource.FromFactory(entry.EntryId, factory);

    private static IReadOnlyDictionary<string, object?> Facts(
        params (string Key, object? Value)[] values) =>
        values.ToDictionary(static item => item.Key, static item => item.Value, StringComparer.Ordinal);

    private sealed class EmptyPlugin : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private sealed class RoutePlugin(int index) : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
        {
            context.AddPage(
                new PluginPageDescriptor(
                    new PluginRouteId($"performance.route-{index}"),
                    new PluginRoutePattern($"/performance/{index}"),
                    $"Performance route {index}"),
                static () => new EmptyPage());
            return ValueTask.CompletedTask;
        }
    }

    private sealed class EmptyPage : PluginPage
    {
        public override void Compose(Ui ui)
        {
        }
    }
}
