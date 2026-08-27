using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using StackExchange.Redis;
using ZFramework.Cluster;

namespace ZFramework.Redis;

public sealed class RedisClusterMapBackend<TKey, TValue> : IClusterMapBackend<TKey, TValue>
    where TKey : notnull
{
    private const string SetScript = """
        local version = redis.call('INCR', KEYS[2])
        redis.call('HSET', KEYS[1], ARGV[1], cjson.encode({ value = ARGV[2], version = version }))
        local sequence = redis.call('INCR', KEYS[3])
        redis.call('XADD', KEYS[4], 'MAXLEN', '~', ARGV[5], '*',
            'sequence', sequence, 'epoch', ARGV[3], 'kind', 'Set',
            'key', ARGV[1], 'value', ARGV[2], 'version', version)
        redis.call('PUBLISH', KEYS[5], cjson.encode({
            sequence = sequence, epoch = tonumber(ARGV[3]), kind = 'Set',
            key = ARGV[1], value = ARGV[2], version = version, timestamp = ARGV[4] }))
        return { version, sequence }
        """;
    private const string RemoveScript = """
        local version = redis.call('INCR', KEYS[2])
        redis.call('HDEL', KEYS[1], ARGV[1])
        local sequence = redis.call('INCR', KEYS[3])
        redis.call('XADD', KEYS[4], 'MAXLEN', '~', ARGV[4], '*',
            'sequence', sequence, 'epoch', ARGV[2], 'kind', 'Remove',
            'key', ARGV[1], 'value', '', 'version', version)
        redis.call('PUBLISH', KEYS[5], cjson.encode({
            sequence = sequence, epoch = tonumber(ARGV[2]), kind = 'Remove',
            key = ARGV[1], value = '', version = version, timestamp = ARGV[3] }))
        return { version, sequence }
        """;

    private readonly IConnectionMultiplexer _connection;
    private readonly IDatabase _database;
    private readonly ISubscriber _subscriber;
    private readonly JsonSerializerOptions _json;
    private readonly int _retention;
    private readonly RedisKey _dataKey;
    private readonly RedisKey _versionKey;
    private readonly RedisKey _sequenceKey;
    private readonly RedisKey _epochKey;
    private readonly RedisKey _streamKey;
    private readonly RedisChannel _channel;
    private readonly ConcurrentDictionary<Guid, Func<ClusterChange<TKey, TValue>, ValueTask>> _handlers = new();
    private readonly Channel<ClusterChange<TKey, TValue>> _messages = Channel.CreateUnbounded<ClusterChange<TKey, TValue>>();
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private readonly CancellationTokenSource _dispose = new();
    private readonly Task _messageLoop;
    private bool _initialized;
    private long _epoch;
    private long _sequence;

    public RedisClusterMapBackend(
        IConnectionMultiplexer connection,
        string @namespace,
        int database = -1,
        int replayRetention = 10_000,
        JsonSerializerOptions? json = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);
        _connection = connection;
        _database = connection.GetDatabase(database);
        _subscriber = connection.GetSubscriber();
        _json = json ?? JsonSerializerOptions.Web;
        _retention = replayRetention;
        string prefix = $"blazorhyper:{@namespace}";
        _dataKey = prefix + ":data";
        _versionKey = prefix + ":version";
        _sequenceKey = prefix + ":sequence";
        _epochKey = prefix + ":epoch";
        _streamKey = prefix + ":events";
        _channel = RedisChannel.Literal(prefix + ":changes");
        _messageLoop = ProcessMessagesAsync(_dispose.Token);
    }

    public long CurrentEpoch => Interlocked.Read(ref _epoch);
    public long CurrentSequence => Interlocked.Read(ref _sequence);

    public async ValueTask<ClusterValue<TValue>> GetAsync(TKey key, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        RedisValue payload = await _database.HashGetAsync(_dataKey, Serialize(key)).WaitAsync(cancellationToken);
        if (payload.IsNull) return new ClusterValue<TValue>(false, default, 0);
        StoredValue stored = JsonSerializer.Deserialize<StoredValue>(payload.ToString(), _json)!;
        return new ClusterValue<TValue>(
            true,
            JsonSerializer.Deserialize<TValue>(stored.Value, _json),
            stored.Version);
    }

    public ValueTask<ClusterChange<TKey, TValue>> SetAsync(
        TKey key,
        TValue value,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(ClusterChangeKind.Set, key, value, cancellationToken);

    public ValueTask<ClusterChange<TKey, TValue>> RemoveAsync(
        TKey key,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(ClusterChangeKind.Remove, key, default, cancellationToken);

    public async ValueTask<IReadOnlyList<ClusterChange<TKey, TValue>>?> ReplayAsync(
        long afterSequence,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        StreamEntry[] entries = await _database.StreamRangeAsync(_streamKey, count: _retention)
            .WaitAsync(cancellationToken);
        ClusterChange<TKey, TValue>[] changes = entries.Select(ParseStream).OrderBy(static item => item.Sequence).ToArray();
        if (changes.Length != 0 && afterSequence + 1 < changes[0].Sequence) return null;
        return changes.Where(item => item.Sequence > afterSequence).ToArray();
    }

    public IDisposable Subscribe(Func<ClusterChange<TKey, TValue>, ValueTask> handler)
    {
        Guid id = Guid.NewGuid();
        _handlers[id] = handler;
        _ = EnsureInitializedAsync();
        return new Subscription(_handlers, id);
    }

    public async ValueTask DisposeAsync()
    {
        _dispose.Cancel();
        await _subscriber.UnsubscribeAsync(_channel);
        _messages.Writer.TryComplete();
        try { await _messageLoop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _dispose.Dispose();
        _initializeGate.Dispose();
    }

    private async ValueTask<ClusterChange<TKey, TValue>> ChangeAsync(
        ClusterChangeKind kind,
        TKey key,
        TValue? value,
        CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        string keyJson = Serialize(key);
        string valueJson = value is null ? string.Empty : Serialize(value);
        long epoch = CurrentEpoch;
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        RedisResult result = kind == ClusterChangeKind.Set
            ? await _database.ScriptEvaluateAsync(
                    SetScript,
                    [_dataKey, _versionKey, _sequenceKey, _streamKey, (RedisKey)_channel.ToString()],
                    [keyJson, valueJson, epoch, timestamp, _retention])
                .WaitAsync(cancellationToken)
            : await _database.ScriptEvaluateAsync(
                    RemoveScript,
                    [_dataKey, _versionKey, _sequenceKey, _streamKey, (RedisKey)_channel.ToString()],
                    [keyJson, epoch, timestamp, _retention])
                .WaitAsync(cancellationToken);
        RedisResult[] values = (RedisResult[])result!;
        long version = (long)values[0];
        long sequence = (long)values[1];
        Interlocked.Exchange(ref _sequence, Math.Max(CurrentSequence, sequence));
        return new ClusterChange<TKey, TValue>(
            sequence,
            epoch,
            kind,
            key,
            value,
            version,
            DateTimeOffset.FromUnixTimeMilliseconds(timestamp));
    }

    private async ValueTask EnsureInitializedAsync()
    {
        if (_initialized) return;
        await _initializeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            await _database.StringSetAsync(_epochKey, 1, when: When.NotExists);
            RedisValue epoch = await _database.StringGetAsync(_epochKey);
            RedisValue sequence = await _database.StringGetAsync(_sequenceKey);
            Interlocked.Exchange(ref _epoch, epoch.IsNull ? 1 : (long)epoch);
            Interlocked.Exchange(ref _sequence, sequence.IsNull ? 0 : (long)sequence);
            await _subscriber.SubscribeAsync(
                _channel,
                (_, payload) =>
                {
                    ClusterChange<TKey, TValue>? change = JsonSerializer.Deserialize<WireChange>(payload.ToString(), _json)?.ToChange(_json);
                    if (change is not null) _messages.Writer.TryWrite(change);
                });
            _initialized = true;
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    private async Task ProcessMessagesAsync(CancellationToken cancellationToken)
    {
        await foreach (ClusterChange<TKey, TValue> change in _messages.Reader.ReadAllAsync(cancellationToken))
        {
            Interlocked.Exchange(ref _epoch, change.Epoch);
            Interlocked.Exchange(ref _sequence, Math.Max(CurrentSequence, change.Sequence));
            foreach (Func<ClusterChange<TKey, TValue>, ValueTask> handler in _handlers.Values)
            {
                await handler(change).ConfigureAwait(false);
            }
        }
    }

    private ClusterChange<TKey, TValue> ParseStream(StreamEntry entry)
    {
        Dictionary<string, string> values = entry.Values.ToDictionary(
            static item => item.Name.ToString(),
            static item => item.Value.ToString(),
            StringComparer.Ordinal);
        return new ClusterChange<TKey, TValue>(
            long.Parse(values["sequence"], System.Globalization.CultureInfo.InvariantCulture),
            long.Parse(values["epoch"], System.Globalization.CultureInfo.InvariantCulture),
            Enum.Parse<ClusterChangeKind>(values["kind"]),
            JsonSerializer.Deserialize<TKey>(values["key"], _json),
            values["kind"] == "Set" ? JsonSerializer.Deserialize<TValue>(values["value"], _json) : default,
            long.Parse(values["version"], System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.UtcNow);
    }

    private string Serialize<T>(T value) => JsonSerializer.Serialize(value, _json);

    private sealed record StoredValue(string Value, long Version);
    private sealed record WireChange(long Sequence, long Epoch, string Kind, string Key, string Value, long Version, long Timestamp)
    {
        public ClusterChange<TKey, TValue> ToChange(JsonSerializerOptions json) => new(
            Sequence,
            Epoch,
            Enum.Parse<ClusterChangeKind>(Kind),
            JsonSerializer.Deserialize<TKey>(Key, json),
            Kind == "Set" ? JsonSerializer.Deserialize<TValue>(Value, json) : default,
            Version,
            DateTimeOffset.FromUnixTimeMilliseconds(Timestamp));
    }

    private sealed class Subscription(
        ConcurrentDictionary<Guid, Func<ClusterChange<TKey, TValue>, ValueTask>> handlers,
        Guid id) : IDisposable
    {
        public void Dispose() => handlers.TryRemove(id, out _);
    }
}
