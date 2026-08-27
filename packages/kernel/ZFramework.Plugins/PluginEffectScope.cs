using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed class PluginEffectScope : IEffectScope
{
    private readonly Lock _gate = new();
    private readonly List<EffectRegistrationImpl> _effects = [];
    private bool _closing;
    private int _disposed;

    public PluginEffectScope(PluginOwner owner, string name = "root")
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Name = !string.IsNullOrWhiteSpace(name)
            ? name
            : throw new ArgumentException("An effect scope name is required.", nameof(name));
    }

    public PluginOwner Owner { get; }
    public string Name { get; }

    public EffectRegistration Add(
        string kind,
        Func<CancellationToken, ValueTask> undo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(undo);

        var registration = new EffectRegistrationImpl(Owner, kind, undo);
        lock (_gate)
        {
            if (_closing || Volatile.Read(ref _disposed) != 0)
            {
                throw new InvalidOperationException(
                    $"Effect scope '{Name}' is closing and cannot accept '{kind}'.");
            }

            _effects.Add(registration);
        }

        return registration;
    }

    public IEffectScope CreateChild(string name)
    {
        var child = new PluginEffectScope(Owner, $"{Name}/{name}");
        try
        {
            Add("child-scope", _ => child.DisposeAsync());
            return child;
        }
        catch
        {
            _ = child.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync() => DisposeAsync(CancellationToken.None);

    internal async ValueTask DisposeAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        EffectRegistrationImpl[] effects;
        lock (_gate)
        {
            _closing = true;
            effects = [.. _effects];
            _effects.Clear();
        }

        List<Exception>? failures = null;
        for (int index = effects.Length - 1; index >= 0; index--)
        {
            try
            {
                await effects[index].UndoAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException(
                $"One or more effects failed while closing scope '{Name}'.",
                failures);
        }
    }

    public EffectScopeSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new EffectScopeSnapshot(
                Name,
                _closing,
                _effects.Select(static effect => effect.Snapshot()).ToArray());
        }
    }

    private sealed class EffectRegistrationImpl(
        PluginOwner owner,
        string kind,
        Func<CancellationToken, ValueTask> undo) : EffectRegistration
    {
        private int _disposed;

        public override EffectId Id { get; } = EffectId.New();
        public override PluginOwner Owner { get; } = owner;
        public override string Kind { get; } = kind;

        public override ValueTask DisposeAsync() => UndoAsync(CancellationToken.None);

        internal async ValueTask UndoAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await undo(cancellationToken).ConfigureAwait(false);
        }

        internal EffectSnapshot Snapshot() => new(
            Id,
            Kind,
            Volatile.Read(ref _disposed) != 0);
    }
}

public sealed record EffectScopeSnapshot(
    string Name,
    bool IsClosing,
    IReadOnlyList<EffectSnapshot> Effects);

public sealed record EffectSnapshot(EffectId Id, string Kind, bool IsDisposed);
