using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using ZFramework.Abstractions;

namespace ZFramework.Plugins.Tests;

public sealed class PluginRuntimeTests
{
    private static readonly SemanticVersion HostApi = new("0.1.0");
    private static readonly Capability<ICounterService> CounterCapability =
        new(new CapabilityId("z.test.counter"));

    [Fact]
    public void Dependency_graph_computes_required_reload_closure_only()
    {
        PluginProfileEntry a = Entry("a", provides: [Declaration(CounterCapability)]);
        PluginProfileEntry b = Entry("b", dependencies: [Required(a)]);
        PluginProfileEntry c = Entry("c", dependencies: [Required(b)]);
        PluginProfileEntry d = Entry("d");
        PluginProfileEntry e = Entry(
            "e",
            requires:
            [
                new CapabilityRequirement(
                    CounterCapability.Id,
                    CapabilityRequirementKind.Optional,
                    OptionalCapabilityChangePolicy.Notify)
            ]);

        PluginDependencyGraph graph = PluginDependencyGraph.Resolve(
            [a, b, c, d, e],
            HostApi,
            development: true);

        Assert.Equal("a", graph.ActivationOrder[0].Value);
        IReadOnlySet<PluginEntryId> closure = graph.GetReloadClosure([a.EntryId]);
        Assert.Contains(a.EntryId, closure);
        Assert.Contains(b.EntryId, closure);
        Assert.Contains(c.EntryId, closure);
        Assert.DoesNotContain(d.EntryId, closure);
        Assert.DoesNotContain(e.EntryId, closure);
    }

    [Fact]
    public void Resolved_optional_capability_orders_provider_before_consumer()
    {
        PluginProfileEntry provider = Entry(
            "z-provider",
            provides: [Declaration(CounterCapability)]);
        PluginProfileEntry consumer = Entry(
            "a-consumer",
            requires:
            [
                new CapabilityRequirement(
                    CounterCapability.Id,
                    CapabilityRequirementKind.Optional,
                    OptionalCapabilityChangePolicy.ReloadConsumer)
            ]);

        PluginDependencyGraph graph = PluginDependencyGraph.Resolve(
            [consumer, provider],
            HostApi,
            development: true);

        Assert.Equal([provider.EntryId, consumer.EntryId], graph.ActivationOrder);
        Assert.Contains(consumer.EntryId, graph.GetReloadClosure([provider.EntryId]));
    }

    [Fact]
    public async Task Collectible_plugin_load_does_not_lock_the_managed_stage_file()
    {
        string repository = FindRepositoryRoot();
        string configuration = new FileInfo(typeof(PluginRuntimeTests).Assembly.Location)
            .Directory?.Parent?.Name ?? throw new InvalidOperationException(
                "Could not determine the current build configuration.");
        string sourceAssembly = Path.Combine(
            repository,
            "tests",
            "plugin-fixtures",
            "ZFramework.TestPlugin.V1",
            "bin",
            configuration,
            "net11.0",
            "ZFramework.TestPlugin.dll");
        string stage = Path.Combine(
            Path.GetTempPath(),
            $"blazorhyper-unlocked-stage-{Guid.NewGuid():n}");
        Directory.CreateDirectory(stage);
        string stagedAssembly = Path.Combine(stage, "ZFramework.TestPlugin.dll");
        File.Copy(sourceAssembly, stagedAssembly);
        var owner = new PluginOwner(
            new PluginEntryId("unlocked-stage"),
            new PluginGeneration(1),
            FiberId.New());
        PluginCandidateSource source = PluginAssemblySource.Create(
            owner.EntryId,
            stagedAssembly,
            "ZFramework.TestPlugin.TestPlugin");

        PluginInstance instance = await source.Load(
            owner,
            TestContext.Current.CancellationToken);
        try
        {
            File.Delete(stagedAssembly);
            Assert.False(File.Exists(stagedAssembly));
        }
        finally
        {
            if (instance.Lifetime is not null)
            {
                await instance.Lifetime.DisposeAsync();
            }
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    [Fact]
    public void Missing_provider_and_required_consumers_become_pending_with_evidence()
    {
        PluginProfileEntry missingProvider = Entry(
            "consumer",
            dependencies:
            [
                new PluginDependency(
                    new PluginId("z.missing"),
                    new SemanticVersionRange("[1.0.0,2.0.0)"),
                    PluginDependencyKind.Required)
            ]);
        PluginProfileEntry downstream = Entry(
            "downstream",
            dependencies: [Required(missingProvider)]);

        PluginDependencyGraph graph = PluginDependencyGraph.Resolve(
            [missingProvider, downstream],
            HostApi,
            development: true);

        Assert.Empty(graph.ActivationOrder);
        Assert.Contains(
            graph.Pending[missingProvider.EntryId],
            static reason => reason.Code == "missing-plugin");
        Assert.Contains(
            graph.Pending[downstream.EntryId],
            static reason => reason.Code == "provider-pending");
    }

    [Fact]
    public void Required_cycle_is_isolated_and_reports_full_path()
    {
        PluginProfileEntry a = Entry("a");
        PluginProfileEntry b = Entry("b", dependencies: [Required(a)]);
        a = Entry("a", dependencies: [Required(b)]);

        PluginDependencyGraph graph = PluginDependencyGraph.Resolve(
            [a, b],
            HostApi,
            development: true);

        Assert.Empty(graph.ActivationOrder);
        Assert.Contains(
            graph.Pending[a.EntryId],
            static reason => reason.Message.Contains("a -> b -> a", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Effects_are_awaited_in_strict_reverse_order()
    {
        var owner = new PluginOwner(
            new PluginEntryId("effects"),
            new PluginGeneration(1),
            FiberId.New());
        var scope = new PluginEffectScope(owner);
        var order = new List<int>();
        scope.Add("one", _ =>
        {
            order.Add(1);
            return ValueTask.CompletedTask;
        });
        scope.Add("two", async cancellationToken =>
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            order.Add(2);
        });
        scope.Add("three", _ =>
        {
            order.Add(3);
            return ValueTask.CompletedTask;
        });

        await scope.DisposeAsync();
        Assert.Equal([3, 2, 1], order);
        Assert.Throws<InvalidOperationException>(
            () => scope.Add("late", _ => ValueTask.CompletedTask));
    }

    [Fact]
    public async Task Lease_manager_blocks_new_work_and_waits_for_drain()
    {
        var owner = new PluginOwner(
            new PluginEntryId("leases"),
            new PluginGeneration(1),
            FiberId.New());
        var manager = new PluginLeaseManager(owner);
        PluginGenerationLease lease = manager.Acquire(PluginLeaseKind.ApiRequest, "request-1");

        manager.BeginQuiescing();
        Assert.Throws<PluginQuiescingException>(
            () => manager.Acquire(PluginLeaseKind.ApiRequest));

        Task waiting = manager.WaitForDrainAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken)
            .AsTask();
        Assert.False(waiting.IsCompleted);
        lease.Dispose();
        await waiting;
        Assert.Empty(manager.Snapshot().Active);
    }

    [Fact]
    public async Task Provider_reload_restarts_required_consumers_but_preserves_independent_plugin()
    {
        var trace = new List<string>();
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry providerV1 = Entry(
            "provider",
            version: "1.0.0",
            provides: [Declaration(CounterCapability)]);
        PluginProfileEntry consumer = Entry(
            "consumer",
            dependencies: [Required(providerV1)],
            requires:
            [
                new CapabilityRequirement(
                    CounterCapability.Id,
                    CapabilityRequirementKind.Required)
            ]);
        PluginProfileEntry independent = Entry("independent");

        PluginApplyResult first = await manager.ApplyAsync(
            [providerV1, consumer, independent],
            [
                Source(providerV1, () => new ProviderPlugin("v1", trace)),
                Source(consumer, () => new ConsumerPlugin(trace)),
                Source(independent, () => new TracePlugin("independent", trace))
            ],
            cancellationToken: TestContext.Current.CancellationToken);
        PluginOwner independentOwner = first.Snapshot.Fibers[independent.EntryId].Owner;

        PluginProfileEntry providerV2 = Entry(
            "provider",
            version: "1.1.0",
            provides: [Declaration(CounterCapability)]);
        consumer = Entry(
            "consumer",
            dependencies: [Required(providerV2)],
            requires:
            [
                new CapabilityRequirement(
                    CounterCapability.Id,
                    CapabilityRequirementKind.Required)
            ]);
        PluginApplyResult second = await manager.ApplyAsync(
            [providerV2, consumer, independent],
            [
                Source(providerV2, () => new ProviderPlugin("v2", trace)),
                Source(consumer, () => new ConsumerPlugin(trace))
            ],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(providerV2.EntryId, second.Affected);
        Assert.Contains(consumer.EntryId, second.Affected);
        Assert.DoesNotContain(independent.EntryId, second.Affected);
        Assert.Equal(independentOwner, second.Snapshot.Fibers[independent.EntryId].Owner);
        Assert.True(
            trace.IndexOf("provider:v2:configure") < trace.LastIndexOf("consumer:configure"));
        Assert.True(
            trace.IndexOf("consumer:cleanup") < trace.IndexOf("provider:v1:cleanup"));

        using PluginCapabilityLease<ICounterService>? service = second.Snapshot.Acquire(
            CounterCapability,
            PluginLeaseKind.ApiRequest);
        Assert.NotNull(service);
        Assert.Equal("v2", service.Value.Version);
    }

    [Fact]
    public async Task Failed_candidate_keeps_last_known_good_snapshot_and_capability()
    {
        var trace = new List<string>();
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry v1 = Entry(
            "provider",
            version: "1.0.0",
            provides: [Declaration(CounterCapability)]);
        PluginApplyResult active = await manager.ApplyAsync(
            [v1],
            [Source(v1, () => new ProviderPlugin("v1", trace))],
            cancellationToken: TestContext.Current.CancellationToken);

        PluginProfileEntry v2 = Entry(
            "provider",
            version: "2.0.0",
            provides: [Declaration(CounterCapability)]);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.ApplyAsync(
                    [v2],
                    [Source(v2, () => new FailingPlugin())],
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());

        Assert.Same(active.Snapshot, manager.Current);
        using PluginCapabilityLease<ICounterService>? service = manager.Current.Acquire(
            CounterCapability,
            PluginLeaseKind.ApiRequest);
        Assert.NotNull(service);
        Assert.Equal("v1", service.Value.Version);
    }

    [Fact]
    public async Task Drain_timeout_rolls_back_atomic_pointer_and_reopens_old_generation()
    {
        var trace = new List<string>();
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry v1 = Entry(
            "provider",
            version: "1.0.0",
            provides: [Declaration(CounterCapability)]);
        PluginApplyResult active = await manager.ApplyAsync(
            [v1],
            [Source(v1, () => new ProviderPlugin("v1", trace))],
            cancellationToken: TestContext.Current.CancellationToken);
        PluginCapabilityLease<ICounterService> held = active.Snapshot.Acquire(
            CounterCapability,
            PluginLeaseKind.Stream) ?? throw new InvalidOperationException();

        PluginProfileEntry v2 = Entry(
            "provider",
            version: "2.0.0",
            provides: [Declaration(CounterCapability)]);
        await Assert.ThrowsAsync<PluginSwapRollbackException>(
            () => manager.ApplyAsync(
                    [v2],
                    [Source(v2, () => new ProviderPlugin("v2", trace))],
                    new PluginApplyOptions(true, TimeSpan.FromMilliseconds(50), TimeSpan.Zero),
                    TestContext.Current.CancellationToken)
                .AsTask());

        Assert.Same(active.Snapshot, manager.Current);
        held.Dispose();
        using PluginCapabilityLease<ICounterService>? reopened = manager.Current.Acquire(
            CounterCapability,
            PluginLeaseKind.ApiRequest);
        Assert.NotNull(reopened);
        Assert.Equal("v1", reopened.Value.Version);
        Assert.Contains("provider:v2:cleanup", trace);
    }

    [Fact]
    public async Task Missing_dependency_can_be_committed_as_visible_pending_fiber()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry pending = Entry(
            "pending",
            dependencies:
            [
                new PluginDependency(
                    new PluginId("z.not-installed"),
                    new SemanticVersionRange("[1.0.0,2.0.0)"),
                    PluginDependencyKind.Required)
            ]);

        PluginApplyResult result = await manager.ApplyAsync(
            [pending],
            [],
            cancellationToken: TestContext.Current.CancellationToken);

        PluginFiber fiber = result.Snapshot.Fibers[pending.EntryId];
        Assert.Equal(PluginFiberState.Pending, fiber.State);
        Assert.Contains(fiber.PendingReasons, static reason => reason.Code == "missing-plugin");
    }

    [Fact]
    public async Task Hot_state_restores_before_probation_and_restore_failure_keeps_old_generation()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry v1Entry = Entry("stateful", version: "1.0.0");
        var v1 = new HotStatePlugin();
        await manager.ApplyAsync(
            [v1Entry],
            [Source(v1Entry, () => v1)],
            cancellationToken: TestContext.Current.CancellationToken);
        v1.Count = 42;

        PluginProfileEntry v2Entry = Entry("stateful", version: "2.0.0");
        var v2 = new HotStatePlugin();
        PluginApplyResult restored = await manager.ApplyAsync(
            [v2Entry],
            [Source(v2Entry, () => v2)],
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(42, v2.Count);
        Assert.Equal(PluginFiberState.Active, restored.Snapshot.Fibers[v2Entry.EntryId].State);

        PluginRuntimeSnapshot lastKnownGood = manager.Current;
        PluginProfileEntry v3Entry = Entry("stateful", version: "3.0.0");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.ApplyAsync(
                    [v3Entry],
                    [Source(v3Entry, () => new HotStatePlugin(failRestore: true))],
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());
        Assert.Same(lastKnownGood, manager.Current);
        Assert.Equal(42, v2.Count);
    }

    [Fact]
    public async Task Snapshot_subscriber_failure_rolls_every_consumer_back_to_last_known_good()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry v1 = Entry("subscriber", version: "1.0.0");
        PluginApplyResult active = await manager.ApplyAsync(
            [v1],
            [Source(v1, () => new TracePlugin("v1", []))],
            cancellationToken: TestContext.Current.CancellationToken);
        using IDisposable subscription = manager.Subscribe(
            (snapshot, _) => snapshot.Revision > active.Snapshot.Revision
                ? ValueTask.FromException(new InvalidOperationException("outlet failed"))
                : ValueTask.CompletedTask);

        PluginProfileEntry v2 = Entry("subscriber", version: "2.0.0");
        await Assert.ThrowsAsync<PluginSwapRollbackException>(
            () => manager.ApplyAsync(
                    [v2],
                    [Source(v2, () => new TracePlugin("v2", []))],
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());

        Assert.Same(active.Snapshot, manager.Current);
        Assert.Equal(PluginFiberState.Active, manager.Current.Fibers[v1.EntryId].State);
    }

    [Fact]
    public async Task Ten_circuit_subscribers_acknowledge_in_parallel_and_release_old_UI_leases()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry v1 = Entry("circuits", version: "1.0.0");
        PluginApplyResult active = await manager.ApplyAsync(
            [v1],
            [Source(v1, static () => new TracePlugin("v1", []))],
            cancellationToken: TestContext.Current.CancellationToken);
        PluginFiber oldFiber = active.Snapshot.Fibers[v1.EntryId];
        PluginGenerationLease[] oldLeases = Enumerable.Range(0, 10)
            .Select(index => oldFiber.Leases.Acquire(
                PluginLeaseKind.UiSession,
                $"circuit-{index}"))
            .ToArray();
        var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscriptions = new List<IDisposable>();
        var nextLeases = new PluginGenerationLease?[10];
        int arrived = 0;
        try
        {
            for (int index = 0; index < 10; index++)
            {
                int circuit = index;
                subscriptions.Add(manager.Subscribe(async (snapshot, cancellationToken) =>
                {
                    if (Interlocked.Increment(ref arrived) == 10) allArrived.TrySetResult();
                    await allArrived.Task.WaitAsync(cancellationToken);
                    oldLeases[circuit].Dispose();
                    nextLeases[circuit] = snapshot.Fibers[v1.EntryId].Leases.Acquire(
                        PluginLeaseKind.UiSession,
                        $"circuit-{circuit}");
                }));
            }

            PluginProfileEntry v2 = Entry("circuits", version: "2.0.0");
            PluginApplyResult swapped = await manager.ApplyAsync(
                [v2],
                [Source(v2, static () => new TracePlugin("v2", []))],
                new PluginApplyOptions(
                    Development: true,
                    DrainTimeout: TimeSpan.FromSeconds(5),
                    ProbationPeriod: TimeSpan.Zero),
                TestContext.Current.CancellationToken);

            Assert.Empty(swapped.RetirementFailures);
            Assert.Empty(oldFiber.Leases.Snapshot().Active);
            Assert.Equal(10, swapped.Snapshot.Fibers[v2.EntryId].Leases.Snapshot().Active.Count);
        }
        finally
        {
            foreach (PluginGenerationLease? lease in nextLeases) lease?.Dispose();
            foreach (PluginGenerationLease lease in oldLeases) lease.Dispose();
            foreach (IDisposable subscription in subscriptions) subscription.Dispose();
        }
    }

    private static PluginCandidateSource Source(
        PluginProfileEntry entry,
        Func<IPlugin> factory) =>
        PluginCandidateSource.FromFactory(entry.EntryId, factory);

    private static PluginProfileEntry Entry(
        string id,
        string version = "1.0.0",
        IReadOnlyList<PluginDependency>? dependencies = null,
        IReadOnlyList<CapabilityDeclaration>? provides = null,
        IReadOnlyList<CapabilityRequirement>? requires = null,
        JsonObject? configuration = null)
    {
        var entryId = new PluginEntryId(id);
        var pluginId = new PluginId($"z.test.{id}");
        return new PluginProfileEntry(
            entryId,
            new PluginManifest(
                pluginId,
                new SemanticVersion(version),
                new SemanticVersionRange("[0.1.0,0.2.0)"),
                $"{id}.dll",
                $"Tests.{id}.Plugin",
                PluginGrade.LivePlugin,
                dependencies ?? [],
                provides ?? [],
                requires ?? [],
                Hash($"{id}:{version}:{configuration?.ToJsonString()}")),
            true,
            configuration ?? []);
    }

    private static PluginDependency Required(PluginProfileEntry provider) =>
        new(
            provider.Manifest.Id,
            new SemanticVersionRange($"[{provider.Manifest.Version},{provider.Manifest.Version}]"),
            PluginDependencyKind.Required,
            provider.EntryId);

    private static CapabilityDeclaration Declaration<T>(Capability<T> capability)
        where T : class =>
        new(
            capability.Id,
            typeof(T).Assembly.GetName().Name!,
            typeof(T).FullName!);

    private static ContentHash Hash(string value) => new(
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant());

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "BlazorHyper.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new DirectoryNotFoundException();
    }

    private interface ICounterService
    {
        string Version { get; }
    }

    private sealed record CounterService(string Version) : ICounterService;

    private sealed class ProviderPlugin(string version, List<string> trace) : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
        {
            trace.Add($"provider:{version}:configure");
            context.Provide(CounterCapability, new CounterService(version));
            context.Effects.Add(
                "provider-trace",
                _ =>
                {
                    trace.Add($"provider:{version}:cleanup");
                    return ValueTask.CompletedTask;
                });
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ConsumerPlugin(List<string> trace) : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
        {
            ICounterService service = context.Require(CounterCapability);
            trace.Add("consumer:configure");
            trace.Add($"consumer:saw:{service.Version}");
            context.Effects.Add(
                "consumer-trace",
                _ =>
                {
                    trace.Add("consumer:cleanup");
                    return ValueTask.CompletedTask;
                });
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TracePlugin(string name, List<string> trace) : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
        {
            trace.Add($"{name}:configure");
            context.Effects.Add(
                $"{name}-trace",
                _ =>
                {
                    trace.Add($"{name}:cleanup");
                    return ValueTask.CompletedTask;
                });
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailingPlugin : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("candidate failed");
    }

    private sealed class HotStatePlugin(bool failRestore = false) : IPlugin
    {
        public int Count { get; set; }

        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask<PluginHotState?> CaptureHotStateAsync(
            IPluginContext context,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<PluginHotState?>(
                new PluginHotState(
                    "1",
                    new JsonObject
                    {
                        ["count"] = Count
                    }));

        public ValueTask RestoreHotStateAsync(
            IPluginContext context,
            PluginHotState state,
            CancellationToken cancellationToken)
        {
            if (failRestore)
            {
                throw new InvalidOperationException("restore failed");
            }

            Count = state.Data["count"]?.GetValue<int>() ?? 0;
            return ValueTask.CompletedTask;
        }
    }
}
