using System.Collections.Concurrent;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.DevReflection;

public sealed class DevObjectHandleRegistry : IDisposable
{
    private readonly ConcurrentDictionary<string, HandleEntry> _handles = new(StringComparer.Ordinal);
    private readonly DevReflectionOptions _options;
    private readonly IDisposable _subscription;
    private int _disposed;

    public DevObjectHandleRegistry(
        PluginGenerationManager generations,
        DevReflectionOptions options)
    {
        _options = options;
        options.Validate();
        _subscription = generations.Subscribe(
            (snapshot, _) =>
            {
                Invalidate(snapshot);
                return ValueTask.CompletedTask;
            });
    }

    public DevObjectHandle Add(object value, PluginOwner? owner = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(value);
        CleanupExpired();
        string id = Guid.NewGuid().ToString("n");
        DateTimeOffset expires = DateTimeOffset.UtcNow.Add(_options.HandleTimeToLive);
        _handles[id] = new HandleEntry(value, owner?.EntryId, owner?.Generation, expires);
        return new DevObjectHandle(
            id,
            owner?.EntryId,
            owner?.Generation,
            value.GetType().FullName ?? value.GetType().Name,
            expires);
    }

    public object Get(
        string id,
        PluginEntryId? expectedEntry = null,
        PluginGeneration? expectedGeneration = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!_handles.TryGetValue(id, out HandleEntry? entry) || entry.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _handles.TryRemove(id, out _);
            throw new KeyNotFoundException($"Reflection object handle '{id}' is missing or expired.");
        }

        if ((expectedEntry is not null && entry.EntryId != expectedEntry) ||
            (expectedGeneration is not null && entry.Generation != expectedGeneration))
        {
            throw new ReflectionGenerationMismatchException(id, expectedGeneration, entry.Generation);
        }

        return entry.Value;
    }

    public bool Release(string id) => _handles.TryRemove(id, out _);

    public int Count
    {
        get
        {
            CleanupExpired();
            return _handles.Count;
        }
    }

    private void Invalidate(PluginRuntimeSnapshot snapshot)
    {
        HashSet<(PluginEntryId, PluginGeneration)> active = snapshot.Fibers.Values
            .Select(static fiber => (fiber.Owner.EntryId, fiber.Owner.Generation))
            .ToHashSet();
        foreach ((string id, HandleEntry entry) in _handles)
        {
            if (entry.EntryId is not null && entry.Generation is not null &&
                !active.Contains((entry.EntryId.Value, entry.Generation.Value)))
            {
                _handles.TryRemove(id, out _);
            }
        }

        CleanupExpired();
    }

    private void CleanupExpired()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach ((string id, HandleEntry entry) in _handles)
        {
            if (entry.ExpiresAt <= now)
            {
                _handles.TryRemove(id, out _);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _subscription.Dispose();
        _handles.Clear();
    }

    private sealed record HandleEntry(
        object Value,
        PluginEntryId? EntryId,
        PluginGeneration? Generation,
        DateTimeOffset ExpiresAt);
}

public sealed class ReflectionGenerationMismatchException(
    string handle,
    PluginGeneration? expected,
    PluginGeneration? actual)
    : InvalidOperationException(
        $"Reflection handle '{handle}' generation mismatch. Expected '{expected}', actual '{actual}'.");
