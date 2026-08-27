using Zui.Css;
using Zui.Reactivity;

namespace Zui.Blazor;

public sealed class ZuiDiagnosticsRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);

    internal IDisposable Register(
        string sessionId,
        CssRegistry css,
        ReactiveRuntime reactive)
    {
        var entry = new Entry(Guid.NewGuid(), css, reactive, DateTimeOffset.UtcNow);
        lock (_gate)
        {
            if (!_sessions.TryAdd(sessionId, entry))
            {
                throw new InvalidOperationException($"Zui diagnostics session '{sessionId}' is already registered.");
            }
        }
        return new SessionLease(this, sessionId, entry.Token);
    }

    public ZuiDiagnosticsSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new ZuiDiagnosticsSnapshot(
                _sessions
                    .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                    .Select(static pair => new ZuiSessionDiagnostics(
                        pair.Key,
                        pair.Value.CreatedAt,
                        pair.Value.Css.Snapshot(),
                        pair.Value.Reactive.Snapshot()))
                    .ToArray(),
                DateTimeOffset.UtcNow);
        }
    }

    public async ValueTask FlushAllAsync(CancellationToken cancellationToken = default)
    {
        ReactiveRuntime[] runtimes;
        lock (_gate)
        {
            runtimes = _sessions.Values.Select(static entry => entry.Reactive).Distinct().ToArray();
        }
        foreach (ReactiveRuntime runtime in runtimes)
        {
            await runtime.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void Unregister(string sessionId, Guid token)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out Entry? entry) && entry.Token == token)
            {
                _sessions.Remove(sessionId);
            }
        }
    }

    private sealed record Entry(
        Guid Token,
        CssRegistry Css,
        ReactiveRuntime Reactive,
        DateTimeOffset CreatedAt);

    private sealed class SessionLease(
        ZuiDiagnosticsRegistry registry,
        string sessionId,
        Guid token) : IDisposable
    {
        private ZuiDiagnosticsRegistry? _registry = registry;
        public void Dispose() =>
            Interlocked.Exchange(ref _registry, null)?.Unregister(sessionId, token);
    }
}

public sealed record ZuiDiagnosticsSnapshot(
    IReadOnlyList<ZuiSessionDiagnostics> Sessions,
    DateTimeOffset CapturedAt);

public sealed record ZuiSessionDiagnostics(
    string SessionId,
    DateTimeOffset CreatedAt,
    CssRegistrySnapshot Css,
    ReactiveRuntimeSnapshot Reactive);
