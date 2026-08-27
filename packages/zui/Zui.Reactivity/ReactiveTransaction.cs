namespace Zui.Reactivity;

public sealed class ReactiveTransaction : IDisposable
{
    private ReactiveRuntime? _runtime;

    internal ReactiveTransaction(ReactiveRuntime runtime, string? reason)
    {
        _runtime = runtime;
        Reason = reason;
    }

    public string? Reason { get; }

    public void Dispose() => Interlocked.Exchange(ref _runtime, null)?.EndTransaction();
}
