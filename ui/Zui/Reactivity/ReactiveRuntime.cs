using System.Collections.Concurrent;

namespace Zui.Reactivity;

public sealed class ReactiveRuntime : IAsyncDisposable
{
    private readonly AsyncLocal<int> _transactionDepth = new();
    private readonly ConcurrentQueue<ReactiveReaction> _pending = new();
    private readonly ConcurrentDictionary<Guid, ReactiveReaction> _reactions = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly IReactiveDispatcher _dispatcher;
    private int _flushScheduled;
    private int _disposed;
    private Exception? _lastDispatchError;

    public ReactiveRuntime(IReactiveDispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? ThreadPoolReactiveDispatcher.Instance;
    }

    public Exception? LastDispatchError => Volatile.Read(ref _lastDispatchError);

    public ReactiveTransaction BeginTransaction(string? reason = null)
    {
        ThrowIfDisposed();
        _transactionDepth.Value++;
        return new ReactiveTransaction(this, reason);
    }

    public void Transaction(Action action, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        using ReactiveTransaction transaction = BeginTransaction(reason);
        action();
    }

    public ReactiveReaction CreateReaction(
        string name,
        Func<ValueTask> invalidated,
        string? owner = null)
    {
        ThrowIfDisposed();
        var reaction = new ReactiveReaction(this, name, invalidated, owner);
        if (!_reactions.TryAdd(reaction.Id, reaction))
        {
            throw new InvalidOperationException("The reaction identifier is already registered.");
        }

        return reaction;
    }

    public Resource<TKey, TValue> CreateResource<TKey, TValue>(
        string name,
        Func<TKey> key,
        Func<TKey, CancellationToken, ValueTask<TValue>> load,
        string? owner = null)
        where TKey : notnull
        => new(this, name, key, load, owner);

    public async ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            Interlocked.Exchange(ref _flushScheduled, 0);
            while (_pending.TryDequeue(out ReactiveReaction? reaction))
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    await reaction.DispatchInvalidatedAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    Volatile.Write(ref _lastDispatchError, exception);
                }
            }
        }
        finally
        {
            _flushGate.Release();
        }

        if (!_pending.IsEmpty)
        {
            ScheduleFlush();
        }
    }

    public ReactiveRuntimeSnapshot Snapshot()
    {
        ReactiveReactionSnapshot[] reactions = _reactions.Values
            .OrderBy(static reaction => reaction.Name, StringComparer.Ordinal)
            .ThenBy(static reaction => reaction.Id)
            .Select(static reaction => reaction.Snapshot())
            .ToArray();

        return new ReactiveRuntimeSnapshot(
            reactions,
            _pending.Count,
            LastDispatchError?.ToString());
    }

    internal void NotifyChanged(ReactiveCell cell)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        foreach (ReactiveReaction reaction in cell.GetSubscribers())
        {
            reaction.Invalidate();
        }

        if (_transactionDepth.Value == 0)
        {
            ScheduleFlush();
        }
    }

    internal void Enqueue(ReactiveReaction reaction) => _pending.Enqueue(reaction);

    internal void Remove(ReactiveReaction reaction) => _reactions.TryRemove(reaction.Id, out _);

    internal void EndTransaction()
    {
        int depth = _transactionDepth.Value;
        if (depth <= 0)
        {
            throw new InvalidOperationException("Reactive transaction scopes were disposed out of order.");
        }

        _transactionDepth.Value = depth - 1;
        if (depth == 1 && !_pending.IsEmpty)
        {
            ScheduleFlush();
        }
    }

    private void ScheduleFlush()
    {
        if (_pending.IsEmpty || Interlocked.Exchange(ref _flushScheduled, 1) != 0)
        {
            return;
        }

        _dispatcher.Post(() => FlushAsync());
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        ReactiveReaction[] reactions = [.. _reactions.Values];
        foreach (ReactiveReaction reaction in reactions)
        {
            reaction.Dispose();
        }

        await _flushGate.WaitAsync().ConfigureAwait(false);
        _flushGate.Release();
        _flushGate.Dispose();
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}

public sealed record ReactiveRuntimeSnapshot(
    IReadOnlyList<ReactiveReactionSnapshot> Reactions,
    int PendingCount,
    string? LastDispatchError);
