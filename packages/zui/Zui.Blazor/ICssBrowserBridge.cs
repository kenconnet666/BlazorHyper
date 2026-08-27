using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Zui.Css;

namespace Zui.Blazor;

public interface ICssBrowserBridge
{
    ValueTask QueueVariablesAsync(
        string sessionId,
        string nodeId,
        CssCspMode mode,
        IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken = default);

    ValueTask InitializeAsync(CancellationToken cancellationToken = default);
}

public sealed class CssBrowserBridge(
    IJSRuntime jsRuntime,
    ILogger<CssBrowserBridge> logger) : ICssBrowserBridge, IAsyncDisposable
{
    private readonly Lock _queueGate = new();
    private readonly Dictionary<string, PendingUpdate> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private IJSObjectReference? _module;
    private bool _ready;
    private int _disposed;

    public async ValueTask QueueVariablesAsync(
        string sessionId,
        string nodeId,
        CssCspMode mode,
        IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var update = new PendingUpdate(
            sessionId,
            nodeId,
            mode,
            new Dictionary<string, string>(variables, StringComparer.Ordinal));
        lock (_queueGate)
        {
            _pending[$"{sessionId}|{nodeId}"] = update;
        }

        if (_ready)
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _ready = true;
        await FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        await _flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _module ??= await jsRuntime
                .InvokeAsync<IJSObjectReference>(
                    "import",
                    cancellationToken,
                    "./_content/Zui.Blazor/zui-css.js")
                .ConfigureAwait(false);

            while (true)
            {
                PendingUpdate[] updates;
                lock (_queueGate)
                {
                    if (_pending.Count == 0)
                    {
                        return;
                    }

                    updates = [.. _pending.Values];
                    _pending.Clear();
                }

                foreach (PendingUpdate update in updates)
                {
                    await _module.InvokeVoidAsync(
                            "applyVariables",
                            cancellationToken,
                            update.SessionId,
                            update.NodeId,
                            update.Variables,
                            update.Mode == CssCspMode.Strict ? "strict" : "fast")
                        .ConfigureAwait(false);
                }
            }
        }
        catch (JSDisconnectedException)
        {
            logger.LogDebug("CSS browser bridge disconnected before pending values were applied.");
        }
        finally
        {
            _flushGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_module is not null)
        {
            try
            {
                await _module.DisposeAsync().ConfigureAwait(false);
            }
            catch (JSDisconnectedException)
            {
            }
        }

        _flushGate.Dispose();
    }

    private sealed record PendingUpdate(
        string SessionId,
        string NodeId,
        CssCspMode Mode,
        IReadOnlyDictionary<string, string> Variables);
}
