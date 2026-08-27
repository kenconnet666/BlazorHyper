using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Zui.Behaviors;

namespace Zui.Blazor;

public interface IBehaviorBrowserBridge
{
    ValueTask SynchronizeAsync(
        string sessionId,
        IReadOnlyList<ZBehaviorNodeSnapshot> nodes,
        CancellationToken cancellationToken = default);

    ValueTask DisposeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);
}

public sealed class BehaviorBrowserBridge(
    IJSRuntime jsRuntime,
    ILogger<BehaviorBrowserBridge> logger) : IBehaviorBrowserBridge, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IJSObjectReference? _module;
    private int _disposed;

    public ValueTask SynchronizeAsync(
        string sessionId,
        IReadOnlyList<ZBehaviorNodeSnapshot> nodes,
        CancellationToken cancellationToken = default) =>
        InvokeAsync("syncBehaviors", sessionId, nodes, cancellationToken);

    public ValueTask DisposeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default) => _module is null
            ? ValueTask.CompletedTask
            : InvokeAsync("disposeBehaviorSession", sessionId, null, cancellationToken);

    private async ValueTask InvokeAsync(
        string method,
        string sessionId,
        IReadOnlyList<ZBehaviorNodeSnapshot>? nodes,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _module ??= await jsRuntime.InvokeAsync<IJSObjectReference>(
                    "import",
                    cancellationToken,
                    "./_content/Zui.Blazor/zui-behaviors.js")
                .ConfigureAwait(false);
            if (nodes is null)
            {
                await _module.InvokeVoidAsync(method, cancellationToken, sessionId)
                    .ConfigureAwait(false);
            }
            else
            {
                await _module.InvokeVoidAsync(method, cancellationToken, sessionId, nodes)
                    .ConfigureAwait(false);
            }
        }
        catch (JSDisconnectedException)
        {
            logger.LogDebug("Behavior browser bridge disconnected during {Method}.", method);
        }
        catch (JSException exception)
        {
            logger.LogError(exception, "Behavior browser lifecycle failed during {Method}.", method);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_module is not null)
        {
            try { await _module.DisposeAsync().ConfigureAwait(false); }
            catch (JSDisconnectedException) { }
        }

        _gate.Dispose();
    }
}
