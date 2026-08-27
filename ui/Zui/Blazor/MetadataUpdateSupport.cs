using System.Collections.Concurrent;
using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(Zui.Blazor.ZuiMetadataUpdateHandler))]

namespace Zui.Blazor;

public static class ZuiMetadataUpdateHandler
{
    private static readonly ConcurrentDictionary<long, WeakReference<Action<IReadOnlyList<Type>?>>> Subscribers = new();
    private static long _nextId;

    public static IDisposable Subscribe(Action<IReadOnlyList<Type>?> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        long id = Interlocked.Increment(ref _nextId);
        Subscribers[id] = new WeakReference<Action<IReadOnlyList<Type>?>>(callback);
        return new Subscription(id, callback);
    }

    public static void ClearCache(Type[]? updatedTypes)
    {
        // Programs are rebuilt by the following UpdateApplication notification. Runtime CSS
        // templates are owner-scoped, so no global Type cache needs to retain collectible types.
    }

    public static void UpdateApplication(Type[]? updatedTypes)
    {
        Notify(updatedTypes);
    }

    private static void Notify(Type[]? updatedTypes)
    {
        foreach ((long id, WeakReference<Action<IReadOnlyList<Type>?>> weak) in Subscribers)
        {
            if (!weak.TryGetTarget(out Action<IReadOnlyList<Type>?>? callback))
            {
                Subscribers.TryRemove(id, out _);
                continue;
            }

            try
            {
                callback(updatedTypes);
            }
            catch
            {
                // The owning component reports render failures through its normal error boundary.
            }
        }
    }

    private sealed class Subscription(long id, Action<IReadOnlyList<Type>?> callback) : IDisposable
    {
        private Action<IReadOnlyList<Type>?>? _callback = callback;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _callback, null) is not null)
            {
                Subscribers.TryRemove(id, out _);
            }
        }
    }
}
