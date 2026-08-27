using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Zui.Reactivity;

/// <summary>
/// Base class used by generated ordinary C# state properties.
/// </summary>
public abstract class ReactiveObject : INotifyPropertyChanged
{
    private readonly Lock _computedGate = new();
    private readonly HashSet<IReactiveComputedCell> _computed =
        new(ReferenceComparer<IReactiveComputedCell>.Instance);
    private ReactiveRuntime? _runtime;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsAttached => Volatile.Read(ref _runtime) is not null;

    public void Attach(ReactiveRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        ReactiveRuntime? current = Interlocked.CompareExchange(ref _runtime, runtime, null);
        if (current is not null && !ReferenceEquals(current, runtime))
        {
            throw new InvalidOperationException(
                "A reactive state object cannot be attached to more than one runtime domain.");
        }

        lock (_computedGate)
        {
            foreach (IReactiveComputedCell computed in _computed)
            {
                computed.Attach(runtime);
            }
        }
    }

    public void Detach(ReactiveRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _runtime, null, runtime), runtime))
        {
            return;
        }

        lock (_computedGate)
        {
            foreach (IReactiveComputedCell computed in _computed)
            {
                computed.Detach(runtime);
            }
        }
    }

    protected T Read<T>(T value, ReactiveCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ReactiveTracking.Track(cell);
        return value;
    }

    protected bool Write<T>(
        ref T field,
        T value,
        ReactiveCell cell,
        IEqualityComparer<T>? comparer = null,
        [CallerMemberName] string? propertyName = null)
    {
        ArgumentNullException.ThrowIfNull(cell);
        comparer ??= EqualityComparer<T>.Default;

        if (comparer.Equals(field, value))
        {
            return false;
        }

        field = value;
        cell.MarkChanged();
        Volatile.Read(ref _runtime)?.NotifyChanged(cell);
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName ?? cell.PropertyName));
        return true;
    }

    protected T ReadComputed<T>(ReactiveComputedCell<T> computed, Func<T> calculate)
    {
        ArgumentNullException.ThrowIfNull(computed);
        ArgumentNullException.ThrowIfNull(calculate);

        ReactiveRuntime? runtime = Volatile.Read(ref _runtime);
        if (runtime is null)
        {
            return calculate();
        }

        lock (_computedGate)
        {
            if (_computed.Add(computed))
            {
                computed.Attach(runtime);
            }
        }

        return computed.Get(calculate);
    }
}
