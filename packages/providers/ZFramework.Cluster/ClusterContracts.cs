namespace ZFramework.Cluster;

public enum NearCacheSyncStrategy { Invalidate, Update, None }
public enum NearCacheReconnectStrategy { ReplayOrClear, Clear }
public enum ClusterChangeKind { Set, Remove, Clear }

public sealed record NearCacheOptions(
    NearCacheSyncStrategy SyncStrategy,
    NearCacheReconnectStrategy ReconnectStrategy,
    int Capacity,
    TimeSpan TimeToLive,
    TimeSpan MaximumIdle,
    bool CacheMisses,
    TimeSpan NegativeCacheTimeToLive)
{
    public static NearCacheOptions Default { get; } = new(
        NearCacheSyncStrategy.Invalidate,
        NearCacheReconnectStrategy.ReplayOrClear,
        10_000,
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(2),
        CacheMisses: false,
        TimeSpan.FromSeconds(5));

    public void Validate()
    {
        if (Capacity <= 0 || TimeToLive <= TimeSpan.Zero || MaximumIdle <= TimeSpan.Zero ||
            NegativeCacheTimeToLive <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(NearCacheOptions));
        }
    }
}

public sealed record ClusterValue<TValue>(bool Found, TValue? Value, long Version);

public sealed record ClusterChange<TKey, TValue>(
    long Sequence,
    long Epoch,
    ClusterChangeKind Kind,
    TKey? Key,
    TValue? Value,
    long Version,
    DateTimeOffset Timestamp);

public interface IClusterMapBackend<TKey, TValue> : IAsyncDisposable
    where TKey : notnull
{
    ValueTask<ClusterValue<TValue>> GetAsync(TKey key, CancellationToken cancellationToken = default);
    ValueTask<ClusterChange<TKey, TValue>> SetAsync(TKey key, TValue value, CancellationToken cancellationToken = default);
    ValueTask<ClusterChange<TKey, TValue>> RemoveAsync(TKey key, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<ClusterChange<TKey, TValue>>?> ReplayAsync(long afterSequence, CancellationToken cancellationToken = default);
    IDisposable Subscribe(Func<ClusterChange<TKey, TValue>, ValueTask> handler);
    long CurrentEpoch { get; }
    long CurrentSequence { get; }
}

public sealed record NearCacheStats(
    long Hits,
    long Misses,
    long Invalidations,
    long Updates,
    long Clears,
    long Evictions,
    long LastSequence,
    long Epoch,
    int Count);
