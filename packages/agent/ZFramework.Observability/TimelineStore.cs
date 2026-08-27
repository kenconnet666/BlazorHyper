using System.Text.Json.Nodes;
using ZFramework.Abstractions;

namespace ZFramework.Observability;

public sealed record TimelineEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Layer,
    string Name,
    string CorrelationId,
    long HostGeneration,
    PluginOwner? PluginOwner,
    string? FiberId,
    string? PageSessionId,
    string? ReactiveTransactionId,
    string? ReloadOperationId,
    JsonObject Data,
    DataClassification Classification);

public sealed class TimelineStore
{
    private readonly Lock _gate = new();
    private readonly TimelineEvent?[] _events;
    private long _sequence;

    public TimelineStore(int capacity = 10_000)
    {
        _events = new TimelineEvent[capacity is > 0 and <= 1_000_000
            ? capacity
            : throw new ArgumentOutOfRangeException(nameof(capacity))];
    }

    public TimelineEvent Add(
        string layer,
        string name,
        string correlationId,
        long hostGeneration,
        PluginOwner? owner = null,
        JsonObject? data = null,
        DataClassification classification = DataClassification.Internal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layer);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        long sequence = Interlocked.Increment(ref _sequence);
        var entry = new TimelineEvent(
            sequence,
            DateTimeOffset.UtcNow,
            layer,
            name,
            correlationId,
            hostGeneration,
            owner,
            owner?.FiberId.ToString(),
            null,
            null,
            null,
            data?.DeepClone().AsObject() ?? [],
            classification);
        lock (_gate)
        {
            _events[(sequence - 1) % _events.Length] = entry;
        }

        return entry;
    }

    public IReadOnlyList<TimelineEvent> Query(
        long afterSequence = 0,
        int limit = 200,
        string? layer = null,
        string? correlationId = null)
    {
        if (limit is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        lock (_gate)
        {
            return _events
                .Where(static entry => entry is not null)
                .Select(static entry => entry!)
                .Where(entry => entry.Sequence > afterSequence)
                .Where(entry => layer is null || string.Equals(entry.Layer, layer, StringComparison.Ordinal))
                .Where(entry => correlationId is null || string.Equals(
                    entry.CorrelationId,
                    correlationId,
                    StringComparison.Ordinal))
                .OrderBy(static entry => entry.Sequence)
                .Take(limit)
                .ToArray();
        }
    }
}

public sealed record AuditEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Subject,
    string Operation,
    ActionRisk Risk,
    string CorrelationId,
    bool Succeeded,
    string? Failure);

public sealed class AuditStore
{
    private readonly Lock _gate = new();
    private readonly Queue<AuditEvent> _events = new();
    private readonly int _capacity;
    private long _sequence;

    public AuditStore(int capacity = 10_000)
    {
        _capacity = capacity is > 0 and <= 1_000_000
            ? capacity
            : throw new ArgumentOutOfRangeException(nameof(capacity));
    }

    public AuditEvent Add(
        string subject,
        string operation,
        ActionRisk risk,
        string correlationId,
        bool succeeded,
        string? failure)
    {
        var entry = new AuditEvent(
            Interlocked.Increment(ref _sequence),
            DateTimeOffset.UtcNow,
            subject,
            operation,
            risk,
            correlationId,
            succeeded,
            failure);
        lock (_gate)
        {
            _events.Enqueue(entry);
            while (_events.Count > _capacity)
            {
                _events.Dequeue();
            }
        }

        return entry;
    }

    public IReadOnlyList<AuditEvent> Snapshot()
    {
        lock (_gate)
        {
            return [.. _events];
        }
    }
}
