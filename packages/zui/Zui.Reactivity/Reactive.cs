namespace Zui.Reactivity;

public static class Reactive
{
    public static void Untracked(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ReactiveReaction? previous = ReactiveTracking.Current;
        ReactiveTracking.Current = null;
        try
        {
            action();
        }
        finally
        {
            ReactiveTracking.Current = previous;
        }
    }

    public static T Untracked<T>(Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        T result = default!;
        Untracked(() =>
        {
            result = read();
        });
        return result;
    }
}
