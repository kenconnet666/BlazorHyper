namespace Zui.Reactivity;

public enum ResourceState
{
    Idle,
    Loading,
    Ready,
    Failed,
    Disposed
}

public sealed class Resource<TKey, TValue> : ReactiveObject, IAsyncDisposable
    where TKey : notnull
{
    private readonly ReactiveCell _stateCell = new(nameof(State));
    private readonly ReactiveCell _dataCell = new(nameof(Data));
    private readonly ReactiveCell _errorCell = new(nameof(Error));
    private readonly ReactiveReaction _keyReaction;
    private readonly Func<TKey> _key;
    private readonly Func<TKey, CancellationToken, ValueTask<TValue>> _load;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private CancellationTokenSource? _requestCancellation;
    private ResourceState _state;
    private TValue? _data;
    private Exception? _error;
    private long _requestVersion;
    private int _disposed;

    internal Resource(
        ReactiveRuntime runtime,
        string name,
        Func<TKey> key,
        Func<TKey, CancellationToken, ValueTask<TValue>> load,
        string? owner)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _key = key ?? throw new ArgumentNullException(nameof(key));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        Attach(runtime);
        _keyReaction = runtime.CreateReaction(
            $"{name}:key",
            () =>
            {
                _ = RefreshAsync();
                return ValueTask.CompletedTask;
            },
            owner);
    }

    public ResourceState State => Read(_state, _stateCell);

    public TValue? Data => Read(_data, _dataCell);

    public Exception? Error => Read(_error, _errorCell);

    public bool IsLoading => State == ResourceState.Loading;

    public async ValueTask RefreshAsync()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _reloadGate.WaitAsync().ConfigureAwait(false);

        CancellationTokenSource requestCancellation;
        TKey key;
        long requestVersion;

        try
        {
            _requestCancellation?.Cancel();
            _requestCancellation?.Dispose();
            requestCancellation = new CancellationTokenSource();
            _requestCancellation = requestCancellation;
            requestVersion = Interlocked.Increment(ref _requestVersion);
            key = _keyReaction.Track(_key);
            Write(ref _error, null, _errorCell);
            Write(ref _state, ResourceState.Loading, _stateCell);
        }
        finally
        {
            _reloadGate.Release();
        }

        try
        {
            TValue data = await _load(key, requestCancellation.Token).ConfigureAwait(false);
            if (requestVersion != Interlocked.Read(ref _requestVersion) || requestCancellation.IsCancellationRequested)
            {
                return;
            }

            Write(ref _data, data, _dataCell);
            Write(ref _state, ResourceState.Ready, _stateCell);
        }
        catch (OperationCanceledException) when (requestCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (requestVersion != Interlocked.Read(ref _requestVersion))
            {
                return;
            }

            Write(ref _error, exception, _errorCell);
            Write(ref _state, ResourceState.Failed, _stateCell);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _keyReaction.Dispose();
        CancellationTokenSource? cancellation = Interlocked.Exchange(ref _requestCancellation, null);
        if (cancellation is not null)
        {
            await cancellation.CancelAsync().ConfigureAwait(false);
            cancellation.Dispose();
        }

        Write(ref _state, ResourceState.Disposed, _stateCell);
        await _reloadGate.WaitAsync().ConfigureAwait(false);
        _reloadGate.Release();
        _reloadGate.Dispose();
    }
}
