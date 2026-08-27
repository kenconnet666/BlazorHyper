using System.Collections.Concurrent;

namespace ZFramework.Cluster;

public sealed class ClusterLocalMap<TKey, TValue> : IAsyncDisposable
    where TKey : notnull
{
    private readonly IClusterMapBackend<TKey, TValue> _backend;
    private readonly NearCacheOptions _options;
    private readonly ConcurrentDictionary<TKey, CacheEntry> _cache = new();
    private readonly SemaphoreSlim _recoveryGate = new(1, 1);
    private IDisposable? _subscription;
    private long _hits;
    private long _misses;
    private long _invalidations;
    private long _updates;
    private long _clears;
    private long _evictions;
    private long _lastSequence;
    private long _epoch;
    private int _disposed;

    public ClusterLocalMap(
        IClusterMapBackend<TKey, TValue> backend,
        NearCacheOptions? options = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _options = options ?? NearCacheOptions.Default;
        _options.Validate();
        _epoch = backend.CurrentEpoch;
        _subscription = backend.Subscribe(ApplyChangeAsync);
    }

    public event Action<TKey>? Invalidated;

    public async ValueTask<ClusterValue<TValue>> GetAsync(
        TKey key,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(key, out CacheEntry? cached) && !cached.IsExpired(now, _options))
        {
            cached.Touch(now);
            Interlocked.Increment(ref _hits);
            return cached.Value;
        }

        _cache.TryRemove(key, out _);
        Interlocked.Increment(ref _misses);
        ClusterValue<TValue> value = await _backend.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (value.Found || _options.CacheMisses)
        {
            Put(key, value, now, isNegative: !value.Found);
        }

        return value;
    }

    public async ValueTask SetAsync(
        TKey key,
        TValue value,
        CancellationToken cancellationToken = default)
    {
        ClusterChange<TKey, TValue> change = await _backend.SetAsync(key, value, cancellationToken)
            .ConfigureAwait(false);
        Put(
            key,
            new ClusterValue<TValue>(true, value, change.Version),
            DateTimeOffset.UtcNow,
            isNegative: false);
    }

    public async ValueTask RemoveAsync(TKey key, CancellationToken cancellationToken = default)
    {
        await _backend.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        _cache.TryRemove(key, out _);
    }

    public async ValueTask ReconnectAsync(CancellationToken cancellationToken = default)
    {
        await _recoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long currentEpoch = _backend.CurrentEpoch;
            if (_options.ReconnectStrategy == NearCacheReconnectStrategy.Clear || currentEpoch != _epoch)
            {
                ClearLocal(currentEpoch, _backend.CurrentSequence);
            }
            else
            {
                IReadOnlyList<ClusterChange<TKey, TValue>>? replay = await _backend
                    .ReplayAsync(Interlocked.Read(ref _lastSequence), cancellationToken)
                    .ConfigureAwait(false);
                if (replay is null)
                {
                    ClearLocal(currentEpoch, _backend.CurrentSequence);
                }
                else
                {
                    foreach (ClusterChange<TKey, TValue> change in replay)
                    {
                        ApplyChangeCore(change);
                    }
                }
            }

            _subscription?.Dispose();
            _subscription = _backend.Subscribe(ApplyChangeAsync);
        }
        finally
        {
            _recoveryGate.Release();
        }
    }

    public NearCacheStats Snapshot() => new(
        Interlocked.Read(ref _hits),
        Interlocked.Read(ref _misses),
        Interlocked.Read(ref _invalidations),
        Interlocked.Read(ref _updates),
        Interlocked.Read(ref _clears),
        Interlocked.Read(ref _evictions),
        Interlocked.Read(ref _lastSequence),
        Interlocked.Read(ref _epoch),
        _cache.Count);

    public void SimulateDisconnect()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        _subscription?.Dispose();
        _subscription = null;
        _cache.Clear();
        _recoveryGate.Dispose();
        return ValueTask.CompletedTask;
    }

    private async ValueTask ApplyChangeAsync(ClusterChange<TKey, TValue> change)
    {
        long last = Interlocked.Read(ref _lastSequence);
        if (change.Epoch != Interlocked.Read(ref _epoch) || change.Sequence > last + 1)
        {
            await ReconnectAsync().ConfigureAwait(false);
            return;
        }

        if (change.Sequence <= last) return;
        ApplyChangeCore(change);
    }

    private void ApplyChangeCore(ClusterChange<TKey, TValue> change)
    {
        Interlocked.Exchange(ref _epoch, change.Epoch);
        Interlocked.Exchange(ref _lastSequence, change.Sequence);
        if (change.Kind == ClusterChangeKind.Clear)
        {
            ClearLocal(change.Epoch, change.Sequence);
            return;
        }

        if (change.Key is null) return;
        if (_options.SyncStrategy == NearCacheSyncStrategy.None) return;
        if (_options.SyncStrategy == NearCacheSyncStrategy.Update && change.Kind == ClusterChangeKind.Set)
        {
            Put(
                change.Key,
                new ClusterValue<TValue>(true, change.Value, change.Version),
                DateTimeOffset.UtcNow,
                isNegative: false);
            Interlocked.Increment(ref _updates);
        }
        else
        {
            _cache.TryRemove(change.Key, out _);
            Interlocked.Increment(ref _invalidations);
            Invalidated?.Invoke(change.Key);
        }
    }

    private void Put(TKey key, ClusterValue<TValue> value, DateTimeOffset now, bool isNegative)
    {
        _cache[key] = new CacheEntry(value, now, isNegative);
        if (_cache.Count <= _options.Capacity) return;
        foreach ((TKey candidate, _) in _cache
                     .OrderBy(static pair => pair.Value.LastAccess)
                     .Take(Math.Max(1, _cache.Count - _options.Capacity)))
        {
            if (_cache.TryRemove(candidate, out _)) Interlocked.Increment(ref _evictions);
        }
    }

    private void ClearLocal(long epoch, long sequence)
    {
        _cache.Clear();
        Interlocked.Exchange(ref _epoch, epoch);
        Interlocked.Exchange(ref _lastSequence, sequence);
        Interlocked.Increment(ref _clears);
    }

    private sealed class CacheEntry(
        ClusterValue<TValue> value,
        DateTimeOffset created,
        bool isNegative)
    {
        private long _lastAccessTicks = created.UtcTicks;
        public ClusterValue<TValue> Value { get; } = value;
        public DateTimeOffset Created { get; } = created;
        public DateTimeOffset LastAccess => new(Interlocked.Read(ref _lastAccessTicks), TimeSpan.Zero);

        public void Touch(DateTimeOffset now) => Interlocked.Exchange(ref _lastAccessTicks, now.UtcTicks);

        public bool IsExpired(DateTimeOffset now, NearCacheOptions options) =>
            now - Created > (isNegative ? options.NegativeCacheTimeToLive : options.TimeToLive) ||
            now - LastAccess > options.MaximumIdle;
    }
}
