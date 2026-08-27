using System.ComponentModel;

namespace Zui.Reactivity;

/// <summary>
/// Runtime metadata for one generated reactive property. Application code should use the
/// generated ordinary property instead of interacting with this type.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ReactiveCell(string propertyName)
{
    private readonly Lock _gate = new();
    private readonly HashSet<ReactiveReaction> _subscribers =
        new(ReferenceComparer<ReactiveReaction>.Instance);
    private long _version;

    public string PropertyName { get; } =
        !string.IsNullOrWhiteSpace(propertyName)
            ? propertyName
            : throw new ArgumentException("A reactive property name is required.", nameof(propertyName));

    public long Version => Interlocked.Read(ref _version);

    internal long MarkChanged() => Interlocked.Increment(ref _version);

    internal void Subscribe(ReactiveReaction reaction)
    {
        lock (_gate)
        {
            _subscribers.Add(reaction);
        }
    }

    internal void Unsubscribe(ReactiveReaction reaction)
    {
        lock (_gate)
        {
            _subscribers.Remove(reaction);
        }
    }

    internal ReactiveReaction[] GetSubscribers()
    {
        lock (_gate)
        {
            return [.. _subscribers];
        }
    }
}
