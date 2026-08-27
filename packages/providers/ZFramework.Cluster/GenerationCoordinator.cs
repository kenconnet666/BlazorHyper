namespace ZFramework.Cluster;

public sealed record GenerationPointer(long Epoch, long Generation, string ContentHash);

public enum GenerationCoordinationKind { Prepare, Ready, Commit, Abort, Retired }

public sealed record GenerationCoordinationEvent(
    long Sequence,
    GenerationCoordinationKind Kind,
    GenerationPointer Pointer,
    string NodeId,
    DateTimeOffset Timestamp,
    string? Reason = null);

public interface IGenerationCoordinationStore
{
    ValueTask<GenerationPointer?> GetActiveAsync(CancellationToken cancellationToken = default);
    ValueTask<bool> CompareExchangeActiveAsync(
        GenerationPointer? expected,
        GenerationPointer candidate,
        CancellationToken cancellationToken = default);
    ValueTask<GenerationCoordinationEvent> AppendAsync(
        GenerationCoordinationKind kind,
        GenerationPointer pointer,
        string nodeId,
        string? reason = null,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<GenerationCoordinationEvent>> ReadAsync(
        long afterSequence,
        CancellationToken cancellationToken = default);
}

public interface IGenerationNode
{
    string NodeId { get; }
    ValueTask<bool> StageAsync(GenerationPointer candidate, CancellationToken cancellationToken);
    ValueTask CommitAsync(GenerationPointer candidate, CancellationToken cancellationToken);
    ValueTask AbortAsync(GenerationPointer candidate, CancellationToken cancellationToken);
}

public sealed class GenerationCoordinator(
    string coordinatorId,
    IGenerationCoordinationStore store)
{
    public async ValueTask<GenerationPublishResult> PublishAsync(
        long generation,
        string contentHash,
        IReadOnlyList<IGenerationNode> nodes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        if (generation <= 0) throw new ArgumentOutOfRangeException(nameof(generation));
        if (nodes.Count == 0) throw new ArgumentException("At least one generation node is required.", nameof(nodes));
        GenerationPointer? expected = await store.GetActiveAsync(cancellationToken).ConfigureAwait(false);
        var candidate = new GenerationPointer((expected?.Epoch ?? 0) + 1, generation, contentHash);
        await store.AppendAsync(
            GenerationCoordinationKind.Prepare,
            candidate,
            coordinatorId,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var ready = new List<IGenerationNode>(nodes.Count);
        foreach (IGenerationNode node in nodes.OrderBy(static node => node.NodeId, StringComparer.Ordinal))
        {
            if (!await node.StageAsync(candidate, cancellationToken).ConfigureAwait(false))
            {
                foreach (IGenerationNode staged in ready)
                {
                    await staged.AbortAsync(candidate, cancellationToken).ConfigureAwait(false);
                }

                await store.AppendAsync(
                    GenerationCoordinationKind.Abort,
                    candidate,
                    node.NodeId,
                    "node rejected candidate",
                    cancellationToken).ConfigureAwait(false);
                return new GenerationPublishResult(false, candidate, expected, ready.Select(static item => item.NodeId).ToArray(), node.NodeId);
            }

            ready.Add(node);
            await store.AppendAsync(
                GenerationCoordinationKind.Ready,
                candidate,
                node.NodeId,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (!await store.CompareExchangeActiveAsync(expected, candidate, cancellationToken).ConfigureAwait(false))
        {
            foreach (IGenerationNode node in ready)
            {
                await node.AbortAsync(candidate, cancellationToken).ConfigureAwait(false);
            }

            await store.AppendAsync(
                GenerationCoordinationKind.Abort,
                candidate,
                coordinatorId,
                "fencing CAS failed",
                cancellationToken).ConfigureAwait(false);
            return new GenerationPublishResult(false, candidate, expected, ready.Select(static item => item.NodeId).ToArray(), "fencing-cas");
        }

        await store.AppendAsync(
            GenerationCoordinationKind.Commit,
            candidate,
            coordinatorId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (IGenerationNode node in ready)
        {
            await node.CommitAsync(candidate, cancellationToken).ConfigureAwait(false);
        }

        return new GenerationPublishResult(true, candidate, expected, ready.Select(static item => item.NodeId).ToArray(), null);
    }
}

public sealed record GenerationPublishResult(
    bool Committed,
    GenerationPointer Candidate,
    GenerationPointer? Previous,
    IReadOnlyList<string> ReadyNodes,
    string? FailureNode);

public sealed class InMemoryGenerationCoordinationStore : IGenerationCoordinationStore
{
    private readonly Lock _gate = new();
    private readonly List<GenerationCoordinationEvent> _events = [];
    private GenerationPointer? _active;
    private long _sequence;

    public ValueTask<GenerationPointer?> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) return ValueTask.FromResult(_active);
    }

    public ValueTask<bool> CompareExchangeActiveAsync(
        GenerationPointer? expected,
        GenerationPointer candidate,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_active != expected || candidate.Epoch <= (_active?.Epoch ?? 0)) return ValueTask.FromResult(false);
            _active = candidate;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<GenerationCoordinationEvent> AppendAsync(
        GenerationCoordinationKind kind,
        GenerationPointer pointer,
        string nodeId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var entry = new GenerationCoordinationEvent(
                ++_sequence,
                kind,
                pointer,
                nodeId,
                DateTimeOffset.UtcNow,
                reason);
            _events.Add(entry);
            return ValueTask.FromResult(entry);
        }
    }

    public ValueTask<IReadOnlyList<GenerationCoordinationEvent>> ReadAsync(
        long afterSequence,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<GenerationCoordinationEvent>>(
                _events.Where(item => item.Sequence > afterSequence).ToArray());
        }
    }
}
