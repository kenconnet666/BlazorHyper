using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public enum PluginLeaseKind
{
    UiSession,
    RenderBatch,
    ApiRequest,
    BackgroundJob,
    JsCallback,
    Stream,
    Effect,
    Resource
}

public sealed class PluginLeaseManager
{
    private readonly Lock _gate = new();
    private readonly Dictionary<LeaseId, LeaseInfo> _leases = [];
    private TaskCompletionSource _drained = NewCompletionSource();
    private bool _accepting = true;

    public PluginLeaseManager(PluginOwner owner)
    {
        Owner = owner;
        _drained.SetResult();
    }

    public PluginOwner Owner { get; }

    public PluginGenerationLease Acquire(
        PluginLeaseKind kind,
        string? correlationId = null,
        string? source = null)
    {
        lock (_gate)
        {
            if (!_accepting)
            {
                throw new PluginQuiescingException(Owner);
            }

            if (_leases.Count == 0)
            {
                _drained = NewCompletionSource();
            }

            var info = new LeaseInfo(
                LeaseId.New(),
                kind,
                DateTimeOffset.UtcNow,
                correlationId,
                source);
            _leases.Add(info.Id, info);
            return new PluginGenerationLease(this, info);
        }
    }

    public void BeginQuiescing()
    {
        lock (_gate)
        {
            _accepting = false;
            if (_leases.Count == 0)
            {
                _drained.TrySetResult();
            }
        }
    }

    internal void CancelQuiescing()
    {
        lock (_gate)
        {
            _accepting = true;
        }
    }

    public async ValueTask WaitForDrainAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        Task drained;
        lock (_gate)
        {
            drained = _drained.Task;
        }

        await drained.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
    }

    public PluginLeaseSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new PluginLeaseSnapshot(
                _accepting,
                _leases.Values
                    .OrderBy(static lease => lease.CreatedAt)
                    .Select(static lease => new PluginLeaseInfo(
                        lease.Id,
                        lease.Kind,
                        lease.CreatedAt,
                        lease.CorrelationId,
                        lease.Source))
                    .ToArray());
        }
    }

    internal void Release(LeaseInfo info)
    {
        lock (_gate)
        {
            _leases.Remove(info.Id);
            if (_leases.Count == 0)
            {
                _drained.TrySetResult();
            }
        }
    }

    private static TaskCompletionSource NewCompletionSource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal sealed record LeaseInfo(
        LeaseId Id,
        PluginLeaseKind Kind,
        DateTimeOffset CreatedAt,
        string? CorrelationId,
        string? Source);
}

public sealed class PluginGenerationLease : IAsyncDisposable, IDisposable
{
    private PluginLeaseManager? _manager;
    private PluginLeaseManager.LeaseInfo? _info;

    internal PluginGenerationLease(
        PluginLeaseManager manager,
        PluginLeaseManager.LeaseInfo info)
    {
        _manager = manager;
        _info = info;
    }

    public LeaseId Id => _info?.Id ?? default;
    public PluginLeaseKind Kind => _info?.Kind ?? default;

    public void Dispose()
    {
        PluginLeaseManager? manager = Interlocked.Exchange(ref _manager, null);
        PluginLeaseManager.LeaseInfo? info = Interlocked.Exchange(ref _info, null);
        if (manager is not null && info is not null)
        {
            manager.Release(info);
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed record PluginLeaseSnapshot(
    bool IsAccepting,
    IReadOnlyList<PluginLeaseInfo> Active);

public sealed record PluginLeaseInfo(
    LeaseId Id,
    PluginLeaseKind Kind,
    DateTimeOffset CreatedAt,
    string? CorrelationId,
    string? Source);

public sealed class PluginQuiescingException(PluginOwner owner)
    : InvalidOperationException($"Plugin generation '{owner}' is quiescing and cannot accept new work.")
{
    public PluginOwner Owner { get; } = owner;
}
