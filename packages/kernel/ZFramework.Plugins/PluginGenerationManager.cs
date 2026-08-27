using System.Collections.Immutable;
using System.Text.Json.Nodes;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed record PluginInstance(
    IPlugin Plugin,
    IAsyncDisposable? Lifetime = null,
    WeakReference? UnloadReference = null);

public sealed record PluginCandidateSource(
    PluginEntryId EntryId,
    Func<PluginOwner, CancellationToken, ValueTask<PluginInstance>> Load)
{
    public static PluginCandidateSource FromFactory(
        PluginEntryId entryId,
        Func<IPlugin> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new PluginCandidateSource(
            entryId,
            (_, _) => ValueTask.FromResult(new PluginInstance(factory())));
    }
}

public sealed record PluginApplyOptions(
    bool Development,
    TimeSpan DrainTimeout,
    TimeSpan ProbationPeriod,
    int UnloadAuditAttempts = 0,
    int MaximumHotStateBytes = 1024 * 1024)
{
    public static PluginApplyOptions DevelopmentDefault { get; } =
        new(true, TimeSpan.FromSeconds(5), TimeSpan.Zero);

    public static PluginApplyOptions ProductionDefault { get; } =
        new(false, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2), 10);
}

public sealed class PluginRuntimeSnapshot
{
    internal PluginRuntimeSnapshot(
        long revision,
        PluginDependencyGraph graph,
        ImmutableDictionary<PluginEntryId, PluginFiber> fibers,
        CapabilitySnapshot capabilities,
        ContributionSnapshot contributions,
        DateTimeOffset capturedAt)
    {
        Revision = revision;
        Graph = graph;
        Fibers = fibers;
        Capabilities = capabilities;
        Contributions = contributions;
        CapturedAt = capturedAt;
    }

    public long Revision { get; }
    public PluginDependencyGraph Graph { get; }
    public ImmutableDictionary<PluginEntryId, PluginFiber> Fibers { get; }
    public CapabilitySnapshot Capabilities { get; }
    public ContributionSnapshot Contributions { get; }
    public DateTimeOffset CapturedAt { get; }

    public PluginCapabilityLease<TContract>? Acquire<TContract>(
        Capability<TContract> capability,
        PluginLeaseKind leaseKind,
        string? correlationId = null)
        where TContract : class
    {
        if (!Capabilities.Registrations.TryGetValue(
                capability.Id,
                out PluginCapabilityStore.CapabilityRegistration? registration))
        {
            return null;
        }

        if (registration.ContractType != typeof(TContract) || registration.Value is not TContract value)
        {
            throw new InvalidOperationException(
                $"Capability '{capability.Id}' contract does not match '{typeof(TContract)}'.");
        }

        if (!Fibers.TryGetValue(registration.Owner.EntryId, out PluginFiber? fiber) ||
            fiber.Owner.Generation != registration.Owner.Generation ||
            fiber.State != PluginFiberState.Active)
        {
            throw new InvalidOperationException(
                $"Capability '{capability.Id}' points at an inactive generation.");
        }

        PluginGenerationLease lease = fiber.Leases.Acquire(leaseKind, correlationId);
        return new PluginCapabilityLease<TContract>(value, lease, registration.Owner);
    }
}

public sealed class PluginCapabilityLease<TContract> : IAsyncDisposable, IDisposable
    where TContract : class
{
    private PluginGenerationLease? _lease;

    internal PluginCapabilityLease(
        TContract value,
        PluginGenerationLease lease,
        PluginOwner owner)
    {
        Value = value;
        _lease = lease;
        Owner = owner;
    }

    public TContract Value { get; }
    public PluginOwner Owner { get; }

    public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed class PluginGenerationManager : IAsyncDisposable
{
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,
        Func<PluginRuntimeSnapshot, CancellationToken, ValueTask>> _subscribers = new();
    private readonly SemanticVersion _hostApi;
    private PluginRuntimeSnapshot _current;
    private int _disposed;

    public PluginGenerationManager(SemanticVersion hostApi)
    {
        _hostApi = hostApi;
        PluginDependencyGraph emptyGraph = PluginDependencyGraph.Resolve([], hostApi, development: false);
        _current = new PluginRuntimeSnapshot(
            0,
            emptyGraph,
            ImmutableDictionary<PluginEntryId, PluginFiber>.Empty,
            new PluginCapabilityStore().Snapshot(),
            new PluginContributionStore().Snapshot(),
            DateTimeOffset.UtcNow);
    }

    public PluginRuntimeSnapshot Current => Volatile.Read(ref _current);

    public IDisposable Subscribe(
        Func<PluginRuntimeSnapshot, CancellationToken, ValueTask> subscriber)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Guid id = Guid.NewGuid();
        if (!_subscribers.TryAdd(id, subscriber))
        {
            throw new InvalidOperationException("Could not register plugin snapshot subscriber.");
        }

        return new PluginSnapshotSubscription(_subscribers, id);
    }

    public async ValueTask<PluginApplyResult> ApplyAsync(
        IReadOnlyList<PluginProfileEntry> profile,
        IReadOnlyList<PluginCandidateSource> sources,
        PluginApplyOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(sources);
        PluginApplyOptions applyOptions = options ?? PluginApplyOptions.DevelopmentDefault;

        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PluginRuntimeSnapshot previous = Current;
            PluginDependencyGraph graph = PluginDependencyGraph.Resolve(
                profile,
                _hostApi,
                applyOptions.Development);
            IReadOnlySet<PluginEntryId> affected = GetAffected(previous.Graph, graph);
            if (affected.Count == 0)
            {
                return PluginApplyResult.NoChanges(previous);
            }

            foreach (PluginEntryId entryId in affected)
            {
                PluginProfileEntry? entry = graph.Nodes.GetValueOrDefault(entryId)?.Entry ??
                                            previous.Graph.Nodes.GetValueOrDefault(entryId)?.Entry;
                if (entry?.Manifest.Grade == PluginGrade.HostPlugin)
                {
                    throw new HostGenerationRequiredException(entryId);
                }
            }

            Dictionary<PluginEntryId, PluginCandidateSource> sourceMap = sources.ToDictionary(
                static source => source.EntryId);
            IReadOnlyDictionary<PluginEntryId, PluginHotState> hotStates =
                await CaptureHotStateAsync(
                        previous,
                        graph,
                        affected,
                        applyOptions.MaximumHotStateBytes,
                        cancellationToken)
                    .ConfigureAwait(false);
            var capabilityStore = new PluginCapabilityStore();
            capabilityStore.Import(previous.Capabilities, affected);
            var contributionStore = new PluginContributionStore();
            contributionStore.Import(previous.Contributions, affected);
            var fibers = previous.Fibers
                .Where(pair => !affected.Contains(pair.Key) && graph.Nodes.ContainsKey(pair.Key))
                .ToImmutableDictionary();
            var builder = fibers.ToBuilder();
            var staged = new List<PluginFiber>();

            try
            {
                foreach ((PluginEntryId pendingEntry, var reasons) in graph.Pending)
                {
                    if (!affected.Contains(pendingEntry) && builder.ContainsKey(pendingEntry))
                    {
                        continue;
                    }

                    PluginProfileEntry entry = graph.Nodes[pendingEntry].Entry;
                    PluginGeneration generation = NextGeneration(previous, pendingEntry);
                    builder[pendingEntry] = new PluginFiber(entry, generation, pendingReasons: reasons);
                }

                foreach (PluginEntryId entryId in graph.ActivationOrder)
                {
                    if (!affected.Contains(entryId))
                    {
                        continue;
                    }

                    if (!sourceMap.TryGetValue(entryId, out PluginCandidateSource? source))
                    {
                        throw new PluginActivationException(
                            entryId,
                            "No candidate source was supplied for an affected active plugin.");
                    }

                    PluginProfileEntry entry = graph.Nodes[entryId].Entry;
                    PluginGeneration generation = NextGeneration(previous, entryId);
                    var fiber = new PluginFiber(entry, generation);
                    staged.Add(fiber);
                    builder[entryId] = fiber;
                    fiber.Transition(PluginFiberState.Staging);

                    PluginInstance instance = await source.Load(fiber.Owner, cancellationToken)
                        .ConfigureAwait(false);
                    ArgumentNullException.ThrowIfNull(instance.Plugin);
                    fiber.AttachPlugin(instance);
                    fiber.Transition(PluginFiberState.Loading);

                    var context = new PluginContext(
                        fiber.Owner,
                        entry,
                        fiber.Effects,
                        capabilityStore,
                        contributionStore);
                    fiber.AttachContext(context);
                    await instance.Plugin.ConfigureAsync(context, cancellationToken).ConfigureAwait(false);
                    if (hotStates.TryGetValue(entryId, out PluginHotState? state))
                    {
                        await instance.Plugin.RestoreHotStateAsync(
                                context,
                                state.DeepCopy(),
                                cancellationToken)
                            .ConfigureAwait(false);
                    }

                    await instance.Plugin.StartAsync(context, cancellationToken).ConfigureAwait(false);
                    fiber.Transition(PluginFiberState.Probation);

                    if (applyOptions.ProbationPeriod > TimeSpan.Zero)
                    {
                        await Task.Delay(
                                applyOptions.ProbationPeriod,
                                TimeProvider.System,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }

                    PluginHealth health = await instance.Plugin
                        .ProbeAsync(context, cancellationToken)
                        .ConfigureAwait(false);
                    if (!health.IsHealthy)
                    {
                        throw new PluginActivationException(
                            entryId,
                            $"Plugin probation failed: {health.Reason}");
                    }
                }

                foreach (PluginFiber fiber in staged)
                {
                    fiber.Transition(PluginFiberState.Active);
                }
            }
            catch (Exception exception)
            {
                await DisposeStagedAsync(staged, exception, cancellationToken).ConfigureAwait(false);
                throw;
            }

            var candidate = new PluginRuntimeSnapshot(
                previous.Revision + 1,
                graph,
                builder.ToImmutable(),
                capabilityStore.Snapshot(),
                contributionStore.Snapshot(),
                DateTimeOffset.UtcNow);
            Volatile.Write(ref _current, candidate);

            try
            {
                await NotifySubscribersAsync(candidate, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception subscriberFailure)
            {
                Volatile.Write(ref _current, previous);
                try
                {
                    await NotifySubscribersAsync(previous, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // The original notification failure remains the rollback evidence.
                }

                foreach (PluginFiber fiber in staged.Where(static fiber => fiber.State == PluginFiberState.Active))
                {
                    fiber.Leases.BeginQuiescing();
                }

                foreach (PluginFiber fiber in staged.Where(static fiber => fiber.State == PluginFiberState.Active))
                {
                    try
                    {
                        await fiber.Leases.WaitForDrainAsync(
                                applyOptions.DrainTimeout,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        // Candidate is already unreachable through the active pointer. Cleanup below
                        // records any retained references through the normal unload audit path.
                    }
                }

                await RollbackCandidateAsync(staged, subscriberFailure, cancellationToken)
                    .ConfigureAwait(false);
                throw new PluginSwapRollbackException(subscriberFailure);
            }

            PluginFiber[] retiring = GetRetiring(previous, affected);
            try
            {
                foreach (PluginFiber fiber in retiring.Where(static fiber => fiber.State == PluginFiberState.Active))
                {
                    fiber.Transition(PluginFiberState.Quiescing);
                    fiber.Leases.BeginQuiescing();
                }

                foreach (PluginFiber fiber in retiring.Where(static fiber => fiber.State == PluginFiberState.Quiescing))
                {
                    await fiber.Leases.WaitForDrainAsync(
                            applyOptions.DrainTimeout,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception drainFailure)
            {
                Volatile.Write(ref _current, previous);
                foreach (PluginFiber fiber in retiring.Where(static fiber => fiber.State == PluginFiberState.Quiescing))
                {
                    fiber.Leases.CancelQuiescing();
                    fiber.Transition(PluginFiberState.Active);
                }

                await RollbackCandidateAsync(staged, drainFailure, cancellationToken).ConfigureAwait(false);
                throw new PluginSwapRollbackException(drainFailure);
            }

            // The old capability snapshot owns implementation objects from the collectible
            // generation. Drop the last-known-good local only after rollback is no longer
            // possible and before the bounded unload audit begins.
            previous = null!;
            IReadOnlyList<PluginRetirementFailure> retirementFailures =
                await RetireAsync(
                        retiring,
                        applyOptions.UnloadAuditAttempts,
                        cancellationToken)
                    .ConfigureAwait(false);
            return new PluginApplyResult(
                candidate,
                affected.OrderBy(static id => id.Value, StringComparer.Ordinal).ToArray(),
                retiring.Select(static fiber => fiber.Owner).ToArray(),
                retirementFailures,
                Changed: true);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _applyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            PluginRuntimeSnapshot current = Current;
            PluginFiber[] fibers = current.Graph.RetirementOrder
                .Where(current.Fibers.ContainsKey)
                .Select(entry => current.Fibers[entry])
                .Concat(current.Fibers.Values.Where(fiber =>
                    !current.Graph.RetirementOrder.Contains(fiber.Entry.EntryId)))
                .Distinct()
                .ToArray();
            PluginDependencyGraph emptyGraph = PluginDependencyGraph.Resolve(
                [],
                _hostApi,
                development: false);
            Volatile.Write(
                ref _current,
                new PluginRuntimeSnapshot(
                    checked(current.Revision + 1),
                    emptyGraph,
                    ImmutableDictionary<PluginEntryId, PluginFiber>.Empty,
                    new PluginCapabilityStore().Snapshot(),
                    new PluginContributionStore().Snapshot(),
                    DateTimeOffset.UtcNow));
            _subscribers.Clear();
            foreach (PluginFiber fiber in fibers.Where(static fiber => fiber.State == PluginFiberState.Active))
            {
                fiber.Transition(PluginFiberState.Quiescing);
                fiber.Leases.BeginQuiescing();
            }

            _ = await RetireAsync(
                    fibers,
                    unloadAuditAttempts: 0,
                    cancellationToken: CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _applyGate.Release();
            _applyGate.Dispose();
        }
    }

    private static IReadOnlySet<PluginEntryId> GetAffected(
        PluginDependencyGraph previous,
        PluginDependencyGraph next)
    {
        var changed = new HashSet<PluginEntryId>();
        foreach (PluginEntryId id in previous.Nodes.Keys.Union(next.Nodes.Keys))
        {
            PluginProfileEntry? oldEntry = previous.Nodes.GetValueOrDefault(id)?.Entry;
            PluginProfileEntry? newEntry = next.Nodes.GetValueOrDefault(id)?.Entry;
            if (oldEntry is null || newEntry is null || !Equivalent(oldEntry, newEntry))
            {
                changed.Add(id);
            }
        }

        var affected = new HashSet<PluginEntryId>(changed);
        affected.UnionWith(previous.GetReloadClosure(changed));
        affected.UnionWith(next.GetReloadClosure(changed));
        return affected;
    }

    private async ValueTask NotifySubscribersAsync(
        PluginRuntimeSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        Task[] notifications = _subscribers.Values
            .ToArray()
            .Select(subscriber => subscriber(snapshot, cancellationToken).AsTask())
            .ToArray();
        if (notifications.Length == 0) return;
        try
        {
            await Task.WhenAll(notifications).ConfigureAwait(false);
        }
        catch
        {
            Exception[] failures = notifications
                .Where(static task => task.IsFaulted)
                .SelectMany(static task => task.Exception!.InnerExceptions)
                .Concat(notifications.Where(static task => task.IsCanceled)
                    .Select(static _ => new TaskCanceledException("Plugin snapshot subscriber was canceled.")))
                .ToArray();
            throw new AggregateException("Plugin snapshot subscriber failed.", failures);
        }
    }

    private static bool Equivalent(PluginProfileEntry left, PluginProfileEntry right) =>
        left.Enabled == right.Enabled &&
        left.Manifest.Id == right.Manifest.Id &&
        left.Manifest.Version == right.Manifest.Version &&
        left.Manifest.ContentHash == right.Manifest.ContentHash &&
        left.Manifest.Grade == right.Manifest.Grade &&
        JsonNode.DeepEquals(left.Configuration, right.Configuration);

    private static async ValueTask<IReadOnlyDictionary<PluginEntryId, PluginHotState>> CaptureHotStateAsync(
        PluginRuntimeSnapshot previous,
        PluginDependencyGraph next,
        IReadOnlySet<PluginEntryId> affected,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (maximumBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        }

        var states = new Dictionary<PluginEntryId, PluginHotState>();
        foreach (PluginEntryId entryId in affected.OrderBy(static id => id.Value, StringComparer.Ordinal))
        {
            if (!next.Nodes.ContainsKey(entryId) ||
                !previous.Fibers.TryGetValue(entryId, out PluginFiber? fiber) ||
                fiber.State != PluginFiberState.Active ||
                fiber.Plugin is null ||
                fiber.Context is null)
            {
                continue;
            }

            PluginHotState? state = await fiber.Plugin.CaptureHotStateAsync(
                    fiber.Context,
                    cancellationToken)
                .ConfigureAwait(false);
            if (state is null)
            {
                continue;
            }

            int bytes = System.Text.Encoding.UTF8.GetByteCount(state.Data.ToJsonString());
            if (bytes > maximumBytes)
            {
                throw new PluginHotStateException(
                    entryId,
                    $"HotState payload is {bytes} bytes; limit is {maximumBytes} bytes.");
            }

            states.Add(entryId, state.DeepCopy());
        }

        return states;
    }

    private static PluginGeneration NextGeneration(
        PluginRuntimeSnapshot previous,
        PluginEntryId entryId) =>
        previous.Fibers.TryGetValue(entryId, out PluginFiber? old)
            ? old.Owner.Generation.Next()
            : new PluginGeneration(1);

    private static PluginFiber[] GetRetiring(
        PluginRuntimeSnapshot previous,
        IReadOnlySet<PluginEntryId> affected)
    {
        var ordered = new List<PluginFiber>();
        foreach (PluginEntryId entry in previous.Graph.RetirementOrder)
        {
            if (affected.Contains(entry) && previous.Fibers.TryGetValue(entry, out PluginFiber? fiber))
            {
                ordered.Add(fiber);
            }
        }

        ordered.AddRange(previous.Fibers
            .Where(pair => affected.Contains(pair.Key) && !ordered.Contains(pair.Value))
            .Select(static pair => pair.Value));
        return [.. ordered];
    }

    private static async ValueTask DisposeStagedAsync(
        IReadOnlyList<PluginFiber> staged,
        Exception failure,
        CancellationToken cancellationToken)
    {
        for (int index = staged.Count - 1; index >= 0; index--)
        {
            PluginFiber fiber = staged[index];
            if (fiber.State is not (PluginFiberState.Failed or PluginFiberState.Disposed))
            {
                if (fiber.State is PluginFiberState.Staging or PluginFiberState.Loading or PluginFiberState.Probation)
                {
                    fiber.Transition(PluginFiberState.Failed, failure.ToString());
                }
            }

            _ = await DisposeFiberResourcesAsync(fiber, cancellationToken).ConfigureAwait(false);
            if (fiber.State == PluginFiberState.Failed)
            {
                fiber.Transition(PluginFiberState.Disposed);
            }
        }
    }

    private static async ValueTask RollbackCandidateAsync(
        IReadOnlyList<PluginFiber> staged,
        Exception failure,
        CancellationToken cancellationToken)
    {
        for (int index = staged.Count - 1; index >= 0; index--)
        {
            PluginFiber fiber = staged[index];
            if (fiber.State == PluginFiberState.Active)
            {
                fiber.Transition(PluginFiberState.RollingBack);
            }

            _ = await DisposeFiberResourcesAsync(fiber, cancellationToken).ConfigureAwait(false);
            if (fiber.State == PluginFiberState.RollingBack)
            {
                fiber.Transition(PluginFiberState.RolledBack, failure.ToString());
                fiber.Transition(PluginFiberState.Disposed);
            }
        }
    }

    private static async ValueTask<IReadOnlyList<PluginRetirementFailure>> RetireAsync(
        IReadOnlyList<PluginFiber> fibers,
        int unloadAuditAttempts,
        CancellationToken cancellationToken)
    {
        var failures = new List<PluginRetirementFailure>();
        foreach (PluginFiber fiber in fibers)
        {
            if (fiber.State == PluginFiberState.Pending)
            {
                fiber.Transition(PluginFiberState.Disposed);
                continue;
            }

            if (fiber.State == PluginFiberState.Active)
            {
                fiber.Transition(PluginFiberState.Quiescing);
                fiber.Leases.BeginQuiescing();
            }

            if (fiber.State != PluginFiberState.Quiescing)
            {
                continue;
            }

            fiber.Transition(PluginFiberState.Unloading);
            try
            {
                WeakReference? unloadReference = await DisposeFiberResourcesAsync(
                        fiber,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (unloadReference is not null && unloadAuditAttempts > 0)
                {
                    PluginUnloadAuditResult audit = await PluginUnloadAudit.WaitForCollectionAsync(
                            unloadReference,
                            unloadAuditAttempts,
                            cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    if (!audit.Collected)
                    {
                        throw new InvalidOperationException(
                            $"Collectible plugin generation remained alive after {audit.Attempts} unload audit attempts.");
                    }
                }

                fiber.Transition(PluginFiberState.Disposed);
            }
            catch (Exception exception)
            {
                fiber.Transition(PluginFiberState.Failed, exception.ToString());
                failures.Add(new PluginRetirementFailure(fiber.Owner, exception.ToString()));
            }
        }

        return failures;
    }

    private static async ValueTask<WeakReference?> DisposeFiberResourcesAsync(
        PluginFiber fiber,
        CancellationToken cancellationToken)
    {
        List<Exception>? failures = null;
        try
        {
            await fiber.Effects.DisposeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures = [exception];
        }

        PluginInstance? instance = fiber.Plugin is null ? null : fiber.DetachPlugin();
        if (instance?.Plugin is IAsyncDisposable disposablePlugin)
        {
            try
            {
                await disposablePlugin.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }

        if (instance?.Lifetime is not null)
        {
            try
            {
                await instance.Lifetime.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException(failures);
        }

        return instance?.UnloadReference;
    }
}

internal sealed class PluginSnapshotSubscription(
    System.Collections.Concurrent.ConcurrentDictionary<Guid,
        Func<PluginRuntimeSnapshot, CancellationToken, ValueTask>> subscribers,
    Guid id) : IDisposable
{
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            subscribers.TryRemove(id, out _);
        }
    }
}

public sealed record PluginApplyResult(
    PluginRuntimeSnapshot Snapshot,
    IReadOnlyList<PluginEntryId> Affected,
    IReadOnlyList<PluginOwner> Retired,
    IReadOnlyList<PluginRetirementFailure> RetirementFailures,
    bool Changed)
{
    public static PluginApplyResult NoChanges(PluginRuntimeSnapshot snapshot) =>
        new(snapshot, [], [], [], false);
}

public sealed record PluginRetirementFailure(PluginOwner Owner, string Failure);

public sealed class PluginActivationException(PluginEntryId entryId, string reason)
    : InvalidOperationException($"Plugin '{entryId}' activation failed: {reason}")
{
    public PluginEntryId EntryId { get; } = entryId;
}

public sealed class PluginSwapRollbackException(Exception cause)
    : InvalidOperationException("Plugin swap was rolled back because old generation leases did not drain.", cause);

public sealed class HostGenerationRequiredException(PluginEntryId entryId)
    : InvalidOperationException(
        $"HostPlugin '{entryId}' changed and requires a host generation restart.")
{
    public PluginEntryId EntryId { get; } = entryId;
}

public sealed class PluginHotStateException(PluginEntryId entryId, string reason)
    : InvalidOperationException($"Plugin '{entryId}' HotState failed: {reason}")
{
    public PluginEntryId EntryId { get; } = entryId;
}
