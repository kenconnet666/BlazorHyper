namespace Zui.Reactivity;

public sealed class ReactiveReaction : IDisposable
{
    private readonly Lock _gate = new();
    private readonly ReactiveRuntime _runtime;
    private readonly Func<ValueTask> _invalidated;
    private HashSet<ReactiveCell> _dependencies = new(ReferenceComparer<ReactiveCell>.Instance);
    private HashSet<ReactiveCell>? _capturing;
    private int _dirty;
    private int _disposed;

    internal ReactiveReaction(
        ReactiveRuntime runtime,
        string name,
        Func<ValueTask> invalidated,
        string? owner)
    {
        _runtime = runtime;
        _invalidated = invalidated ?? throw new ArgumentNullException(nameof(invalidated));
        Name = !string.IsNullOrWhiteSpace(name)
            ? name
            : throw new ArgumentException("A reaction name is required.", nameof(name));
        Owner = owner;
    }

    public Guid Id { get; } = Guid.NewGuid();

    public string Name { get; }

    public string? Owner { get; }

    public bool IsDirty => Volatile.Read(ref _dirty) != 0;

    public void Track(Action read)
    {
        ArgumentNullException.ThrowIfNull(read);
        ThrowIfDisposed();

        var next = new HashSet<ReactiveCell>(ReferenceComparer<ReactiveCell>.Instance);
        lock (_gate)
        {
            if (_capturing is not null)
            {
                throw new InvalidOperationException(
                    $"Reactive reaction '{Name}' cannot start an overlapping tracking scope.");
            }

            _capturing = next;
        }

        ReactiveReaction? previous = ReactiveTracking.Current;
        ReactiveTracking.Current = this;
        bool succeeded = false;

        try
        {
            read();
            succeeded = true;
        }
        finally
        {
            ReactiveTracking.Current = previous;
            if (succeeded)
            {
                CompleteCapture(next);
            }
            else
            {
                CancelCapture(next);
            }
        }
    }

    public T Track<T>(Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        T result = default!;
        Track(() =>
        {
            result = read();
        });
        return result;
    }

    internal void TrackDependency(ReactiveCell cell)
    {
        lock (_gate)
        {
            _capturing?.Add(cell);
        }
    }

    internal void Invalidate()
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _dirty, 1) != 0)
        {
            return;
        }

        _runtime.Enqueue(this);
    }

    internal async ValueTask DispatchInvalidatedAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _dirty, 0) == 0)
        {
            return;
        }

        await _invalidated().ConfigureAwait(false);
    }

    internal ReactiveReactionSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new ReactiveReactionSnapshot(
                Id,
                Name,
                Owner,
                IsDirty,
                _dependencies
                    .OrderBy(static dependency => dependency.PropertyName, StringComparer.Ordinal)
                    .Select(static dependency =>
                        new ReactiveDependencySnapshot(dependency.PropertyName, dependency.Version))
                    .ToArray());
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        HashSet<ReactiveCell> dependencies;
        lock (_gate)
        {
            dependencies = _dependencies;
            _dependencies = new HashSet<ReactiveCell>(ReferenceComparer<ReactiveCell>.Instance);
            _capturing = null;
        }

        foreach (ReactiveCell dependency in dependencies)
        {
            dependency.Unsubscribe(this);
        }

        _runtime.Remove(this);
    }

    private void CompleteCapture(HashSet<ReactiveCell> next)
    {
        HashSet<ReactiveCell> previous;
        lock (_gate)
        {
            if (!ReferenceEquals(_capturing, next))
            {
                throw new InvalidOperationException("Reactive tracking scopes cannot overlap for one reaction.");
            }

            previous = _dependencies;
            _dependencies = next;
            _capturing = null;
        }

        foreach (ReactiveCell removed in previous)
        {
            if (!next.Contains(removed))
            {
                removed.Unsubscribe(this);
            }
        }

        foreach (ReactiveCell added in next)
        {
            if (!previous.Contains(added))
            {
                added.Subscribe(this);
            }
        }
    }

    private void CancelCapture(HashSet<ReactiveCell> next)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_capturing, next))
            {
                _capturing = null;
            }
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}

public sealed record ReactiveReactionSnapshot(
    Guid Id,
    string Name,
    string? Owner,
    bool IsDirty,
    IReadOnlyList<ReactiveDependencySnapshot> Dependencies);

public sealed record ReactiveDependencySnapshot(string Property, long Version);
