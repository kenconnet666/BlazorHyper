namespace Zui.Reactivity;

public sealed class ReactiveEffect : IAsyncDisposable
{
    private readonly Func<IAsyncDisposable?> _run;
    private readonly ReactiveReaction _reaction;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IAsyncDisposable? _cleanup;
    private int _disposed;

    private ReactiveEffect(
        ReactiveRuntime runtime,
        string name,
        Func<IAsyncDisposable?> run,
        string? owner)
    {
        _run = run;
        _reaction = runtime.CreateReaction(name, RunAsync, owner);
    }

    public static async ValueTask<ReactiveEffect> StartAsync(
        ReactiveRuntime runtime,
        string name,
        Func<IAsyncDisposable?> run,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(run);

        var effect = new ReactiveEffect(runtime, name, run, owner);
        await effect.RunAsync().ConfigureAwait(false);
        return effect;
    }

    private async ValueTask RunAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cleanup is not null)
            {
                await _cleanup.DisposeAsync().ConfigureAwait(false);
                _cleanup = null;
            }

            _reaction.Track(() => _cleanup = _run());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _reaction.Dispose();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cleanup is not null)
            {
                await _cleanup.DisposeAsync().ConfigureAwait(false);
                _cleanup = null;
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}

public static class ReactiveCleanup
{
    public static IAsyncDisposable Create(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        return new DelegateCleanup(cleanup);
    }

    private sealed class DelegateCleanup(Action cleanup) : IAsyncDisposable
    {
        private Action? _cleanup = cleanup;

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _cleanup, null)?.Invoke();
            return ValueTask.CompletedTask;
        }
    }
}
