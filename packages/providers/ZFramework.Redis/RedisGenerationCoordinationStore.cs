using System.Text.Json;
using StackExchange.Redis;
using ZFramework.Cluster;

namespace ZFramework.Redis;

public sealed class RedisGenerationCoordinationStore : IGenerationCoordinationStore
{
    private const string CompareExchangeScript = """
        local current = redis.call('GET', KEYS[1])
        if ARGV[1] == '' then
            if current then return 0 end
        else
            if current ~= ARGV[1] then return 0 end
        end
        redis.call('SET', KEYS[1], ARGV[2])
        return 1
        """;

    private readonly IDatabase _database;
    private readonly RedisKey _activeKey;
    private readonly RedisKey _sequenceKey;
    private readonly RedisKey _streamKey;
    private readonly JsonSerializerOptions _json;

    public RedisGenerationCoordinationStore(
        IConnectionMultiplexer connection,
        string @namespace = "generations",
        int database = -1,
        JsonSerializerOptions? json = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);
        _database = connection.GetDatabase(database);
        string prefix = $"blazorhyper:{@namespace}";
        _activeKey = prefix + ":active";
        _sequenceKey = prefix + ":sequence";
        _streamKey = prefix + ":events";
        _json = json ?? JsonSerializerOptions.Web;
    }

    public async ValueTask<GenerationPointer?> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        RedisValue value = await _database.StringGetAsync(_activeKey).WaitAsync(cancellationToken);
        return value.IsNull ? null : JsonSerializer.Deserialize<GenerationPointer>(value.ToString(), _json);
    }

    public async ValueTask<bool> CompareExchangeActiveAsync(
        GenerationPointer? expected,
        GenerationPointer candidate,
        CancellationToken cancellationToken = default)
    {
        string expectedJson = expected is null ? string.Empty : JsonSerializer.Serialize(expected, _json);
        string candidateJson = JsonSerializer.Serialize(candidate, _json);
        RedisResult result = await _database.ScriptEvaluateAsync(
                CompareExchangeScript,
                [_activeKey],
                [expectedJson, candidateJson])
            .WaitAsync(cancellationToken);
        return (long)result == 1;
    }

    public async ValueTask<GenerationCoordinationEvent> AppendAsync(
        GenerationCoordinationKind kind,
        GenerationPointer pointer,
        string nodeId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        long sequence = await _database.StringIncrementAsync(_sequenceKey).WaitAsync(cancellationToken);
        var entry = new GenerationCoordinationEvent(
            sequence,
            kind,
            pointer,
            nodeId,
            DateTimeOffset.UtcNow,
            reason);
        await _database.StreamAddAsync(
                _streamKey,
                [
                    new NameValueEntry("sequence", sequence),
                    new NameValueEntry("payload", JsonSerializer.Serialize(entry, _json))
                ],
                maxLength: 10_000,
                useApproximateMaxLength: true)
            .WaitAsync(cancellationToken);
        return entry;
    }

    public async ValueTask<IReadOnlyList<GenerationCoordinationEvent>> ReadAsync(
        long afterSequence,
        CancellationToken cancellationToken = default)
    {
        StreamEntry[] entries = await _database.StreamRangeAsync(_streamKey, count: 10_000)
            .WaitAsync(cancellationToken);
        return entries
            .Select(static entry => entry.Values.ToDictionary(
                static pair => pair.Name.ToString(),
                static pair => pair.Value.ToString(),
                StringComparer.Ordinal))
            .Where(values => long.Parse(values["sequence"], System.Globalization.CultureInfo.InvariantCulture) > afterSequence)
            .Select(values => JsonSerializer.Deserialize<GenerationCoordinationEvent>(values["payload"], _json)!)
            .OrderBy(static entry => entry.Sequence)
            .ToArray();
    }
}
