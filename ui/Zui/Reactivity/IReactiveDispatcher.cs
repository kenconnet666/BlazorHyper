namespace Zui.Reactivity;

public interface IReactiveDispatcher
{
    void Post(Func<ValueTask> work);
}

public sealed class ThreadPoolReactiveDispatcher : IReactiveDispatcher
{
    public static ThreadPoolReactiveDispatcher Instance { get; } = new();

    private ThreadPoolReactiveDispatcher()
    {
    }

    public void Post(Func<ValueTask> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        ThreadPool.UnsafeQueueUserWorkItem(
            static async callback =>
            {
                try
                {
                    await callback().ConfigureAwait(false);
                }
                catch
                {
                    // Runtime failures are retained by ReactiveRuntime and exposed through diagnostics.
                }
            },
            work,
            preferLocal: false);
    }
}
