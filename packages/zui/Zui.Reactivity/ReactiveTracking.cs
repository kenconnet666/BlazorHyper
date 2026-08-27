namespace Zui.Reactivity;

internal static class ReactiveTracking
{
    private static readonly AsyncLocal<ReactiveReaction?> CurrentReaction = new();

    public static ReactiveReaction? Current
    {
        get => CurrentReaction.Value;
        set => CurrentReaction.Value = value;
    }

    public static void Track(ReactiveCell cell) => Current?.TrackDependency(cell);
}
