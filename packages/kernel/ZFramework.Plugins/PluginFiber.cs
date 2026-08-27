using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public enum PluginFiberState
{
    Pending,
    Staging,
    Loading,
    Probation,
    Active,
    Quiescing,
    Unloading,
    Disposed,
    Failed,
    RollingBack,
    RolledBack
}

public sealed class PluginFiber
{
    private static readonly IReadOnlyDictionary<PluginFiberState, PluginFiberState[]> AllowedTransitions =
        new Dictionary<PluginFiberState, PluginFiberState[]>
        {
            [PluginFiberState.Pending] = [PluginFiberState.Staging, PluginFiberState.Disposed],
            [PluginFiberState.Staging] = [PluginFiberState.Loading, PluginFiberState.Pending, PluginFiberState.Failed],
            [PluginFiberState.Loading] = [PluginFiberState.Probation, PluginFiberState.Failed],
            [PluginFiberState.Probation] = [PluginFiberState.Active, PluginFiberState.RollingBack, PluginFiberState.Failed],
            [PluginFiberState.Active] = [PluginFiberState.Quiescing, PluginFiberState.RollingBack],
            [PluginFiberState.Quiescing] = [PluginFiberState.Active, PluginFiberState.Unloading, PluginFiberState.RollingBack],
            [PluginFiberState.Unloading] = [PluginFiberState.Disposed, PluginFiberState.Failed],
            [PluginFiberState.Failed] = [PluginFiberState.Disposed, PluginFiberState.RollingBack],
            [PluginFiberState.RollingBack] = [PluginFiberState.RolledBack],
            [PluginFiberState.RolledBack] = [PluginFiberState.Disposed],
            [PluginFiberState.Disposed] = []
        };

    private readonly Lock _gate = new();
    private PluginFiberState _state;
    private string? _lastFailure;

    internal PluginFiber(
        PluginProfileEntry entry,
        PluginGeneration generation,
        IPlugin? plugin = null,
        IReadOnlyList<PluginPendingReason>? pendingReasons = null)
    {
        Entry = entry;
        Owner = new PluginOwner(entry.EntryId, generation, FiberId.New());
        Plugin = plugin;
        Effects = new PluginEffectScope(Owner);
        Leases = new PluginLeaseManager(Owner);
        PendingReasons = pendingReasons ?? [];
        _state = PluginFiberState.Pending;
    }

    public PluginProfileEntry Entry { get; }
    public PluginOwner Owner { get; }
    public IPlugin? Plugin { get; private set; }
    public IPluginContext? Context { get; private set; }
    public IAsyncDisposable? GenerationLifetime { get; private set; }
    public WeakReference? UnloadReference { get; private set; }
    public PluginEffectScope Effects { get; }
    public PluginLeaseManager Leases { get; }
    public IReadOnlyList<PluginPendingReason> PendingReasons { get; private set; }

    public PluginFiberState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public void Transition(PluginFiberState next, string? failure = null)
    {
        lock (_gate)
        {
            if (!AllowedTransitions[_state].Contains(next))
            {
                throw new InvalidOperationException(
                    $"Plugin fiber '{Owner}' cannot transition from {_state} to {next}.");
            }

            if (next == PluginFiberState.Failed && string.IsNullOrWhiteSpace(failure))
            {
                throw new ArgumentException("A failed fiber transition requires evidence.", nameof(failure));
            }

            _state = next;
            if (failure is not null)
            {
                _lastFailure = failure;
            }
        }
    }

    internal void AttachPlugin(PluginInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        lock (_gate)
        {
            if (_state is not (PluginFiberState.Pending or PluginFiberState.Staging) || Plugin is not null)
            {
                throw new InvalidOperationException("A plugin instance can only be attached once during staging.");
            }

            Plugin = instance.Plugin;
            GenerationLifetime = instance.Lifetime;
            UnloadReference = instance.UnloadReference;
        }
    }

    internal PluginInstance DetachPlugin()
    {
        lock (_gate)
        {
            IPlugin plugin = Plugin ?? throw new InvalidOperationException("Plugin instance is not attached.");
            var instance = new PluginInstance(plugin, GenerationLifetime, UnloadReference);
            Plugin = null;
            Context = null;
            GenerationLifetime = null;
            UnloadReference = null;
            return instance;
        }
    }

    internal void AttachContext(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (_gate)
        {
            if (Plugin is null || Context is not null || _state != PluginFiberState.Loading)
            {
                throw new InvalidOperationException("Plugin context can only be attached during loading.");
            }

            Context = context;
        }
    }

    public void SetPending(IReadOnlyList<PluginPendingReason> reasons)
    {
        ArgumentNullException.ThrowIfNull(reasons);
        lock (_gate)
        {
            if (_state != PluginFiberState.Staging)
            {
                throw new InvalidOperationException("Only a staging fiber can return to pending.");
            }

            PendingReasons = reasons;
            _state = PluginFiberState.Pending;
        }
    }

    public PluginFiberSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new PluginFiberSnapshot(
                Owner,
                Entry.Manifest.Id,
                Entry.Manifest.Version,
                _state,
                PendingReasons,
                Effects.Snapshot(),
                Leases.Snapshot(),
                _lastFailure);
        }
    }
}

public sealed record PluginFiberSnapshot(
    PluginOwner Owner,
    PluginId PluginId,
    SemanticVersion Version,
    PluginFiberState State,
    IReadOnlyList<PluginPendingReason> PendingReasons,
    EffectScopeSnapshot Effects,
    PluginLeaseSnapshot Leases,
    string? LastFailure);
