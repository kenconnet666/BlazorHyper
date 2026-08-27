using System.Collections.Concurrent;

namespace ZFramework.Cluster;

public sealed class InMemoryClusterMapBackend<TKey, TValue> : IClusterMapBackend<TKey, TValue>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, ClusterValue<TValue>> _values = new();
    private readonly ConcurrentDictionary<Guid, Func<ClusterChange<TKey, TValue>, ValueTask>> _subscribers = new();
    private readonly Lock _eventGate = new();
    private readonly Queue<ClusterChange<TKey, TValue>> _events = new();
    private readonly int _retention;
    private long _sequence;
    private long _version;
    private long _epoch = 1;

    public InMemoryClusterMapBackend(int replayRetention = 10_000)
    {
        _retention = replayRetention > 0 ? replayRetention : throw new ArgumentOutOfRangeException(nameof(replayRetention));
    }

    public long CurrentEpoch => Interlocked.Read(ref _epoch);
    public long CurrentSequence => Interlocked.Read(ref _sequence);

    public ValueTask<ClusterValue<TValue>> GetAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(
            _values.TryGetValue(key, out ClusterValue<TValue>? value)
                ? value
                : new ClusterValue<TValue>(false, default, Interlocked.Read(ref _version)));
    }

    public async ValueTask<ClusterChange<TKey, TValue>> SetAsync(
        TKey key,
        TValue value,
        CancellationToken cancellationToken = default)
    {
        long version = Interlocked.Increment(ref _version);
        _values[key] = new ClusterValue<TValue>(true, value, version);
        return await PublishAsync(ClusterChangeKind.Set, key, value, version, cancellationToken);
    }

    public async ValueTask<ClusterChange<TKey, TValue>> RemoveAsync(
        TKey key,
        CancellationToken cancellationToken = default)
    {
        long version = Interlocked.Increment(ref _version);
        _values.TryRemove(key, out _);
        return await PublishAsync(ClusterChangeKind.Remove, key, default, version, cancellationToken);
    }

    public ValueTask<IReadOnlyList<ClusterChange<TKey, TValue>>?> ReplayAsync(
        long afterSequence,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_eventGate)
        {
            long first = _events.Count == 0 ? _sequence + 1 : _events.Peek().Sequence;
            if (afterSequence + 1 < first)
            {
                return ValueTask.FromResult<IReadOnlyList<ClusterChange<TKey, TValue>>?>(null);
            }

            return ValueTask.FromResult<IReadOnlyList<ClusterChange<TKey, TValue>>?>(
                _events.Where(item => item.Sequence > afterSequence).ToArray());
        }
    }

    public IDisposable Subscribe(Func<ClusterChange<TKey, TValue>, ValueTask> handler)
    {
        Guid id = Guid.NewGuid();
        _subscribers[id] = handler;
        return new Subscription(_subscribers, id);
    }

    public void AdvanceEpoch() => Interlocked.Increment(ref _epoch);

    public ValueTask DisposeAsync()
    {
        _subscribers.Clear();
        _values.Clear();
        lock (_eventGate) _events.Clear();
        return ValueTask.CompletedTask;
    }

    private async ValueTask<ClusterChange<TKey, TValue>> PublishAsync(
        ClusterChangeKind kind,
        TKey? key,
        TValue? value,
        long version,
        CancellationToken cancellationToken)
    {
        var change = new ClusterChange<TKey, TValue>(
            Interlocked.Increment(ref _sequence),
            CurrentEpoch,
            kind,
            key,
            value,
            version,
            DateTimeOffset.UtcNow);
        lock (_eventGate)
        {
            _events.Enqueue(change);
            while (_events.Count > _retention) _events.Dequeue();
        }

        foreach (Func<ClusterChange<TKey, TValue>, ValueTask> subscriber in _subscribers.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await subscriber(change).ConfigureAwait(false);
        }

        return change;
    }

    private sealed class Subscription(
        ConcurrentDictionary<Guid, Func<ClusterChange<TKey, TValue>, ValueTask>> subscribers,
        Guid id) : IDisposable
    {
        public void Dispose() => subscribers.TryRemove(id, out _);
    }
}
