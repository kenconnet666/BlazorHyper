using System.ComponentModel;

namespace Zui.Reactivity;

internal interface IReactiveComputedCell
{
    void Attach(ReactiveRuntime runtime);
    void Detach(ReactiveRuntime runtime);
}

/// <summary>
/// Generated backing storage for a normal computed C# property.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ReactiveComputedCell<T>(string propertyName) : IReactiveComputedCell
{
    private readonly Lock _gate = new();
    private readonly ReactiveCell _output = new(propertyName);
    private ReactiveRuntime? _runtime;
    private ReactiveReaction? _reaction;
    private T _cached = default!;
    private bool _hasValue;
    private bool _dirty = true;
    private bool _computing;

    void IReactiveComputedCell.Attach(ReactiveRuntime runtime) => Attach(runtime);

    void IReactiveComputedCell.Detach(ReactiveRuntime runtime) => Detach(runtime);

    public T Get(Func<T> calculate)
    {
        ArgumentNullException.ThrowIfNull(calculate);
        ReactiveTracking.Track(_output);

        lock (_gate)
        {
            if (!_dirty && _hasValue)
            {
                return _cached;
            }

            if (_computing)
            {
                throw new InvalidOperationException(
                    $"Cyclic computed dependency detected while evaluating '{_output.PropertyName}'.");
            }

            _computing = true;
            try
            {
                _cached = _reaction is null
                    ? calculate()
                    : _reaction.Track(calculate);
                _hasValue = true;
                _dirty = false;
                return _cached;
            }
            finally
            {
                _computing = false;
            }
        }
    }

    internal void Attach(ReactiveRuntime runtime)
    {
        lock (_gate)
        {
            if (_runtime is not null && !ReferenceEquals(_runtime, runtime))
            {
                throw new InvalidOperationException(
                    "A computed property cannot be attached to more than one runtime domain.");
            }

            if (_reaction is not null)
            {
                return;
            }

            _runtime = runtime;
            _dirty = true;
            _reaction = runtime.CreateReaction(
                $"computed:{_output.PropertyName}",
                () =>
                {
                    bool notify;
                    lock (_gate)
                    {
                        notify = !_dirty;
                        _dirty = true;
                    }

                    if (notify)
                    {
                        _output.MarkChanged();
                        runtime.NotifyChanged(_output);
                    }

                    return ValueTask.CompletedTask;
                });
        }
    }

    internal void Detach(ReactiveRuntime runtime)
    {
        ReactiveReaction? reaction;
        lock (_gate)
        {
            if (!ReferenceEquals(_runtime, runtime))
            {
                return;
            }

            reaction = _reaction;
            _reaction = null;
            _runtime = null;
            _dirty = true;
        }

        reaction?.Dispose();
    }
}
