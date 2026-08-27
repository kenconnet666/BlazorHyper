using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using ZFramework.Abstractions;
using ZFramework.Plugins;
using Zui.Blazor;

namespace ZFramework.Web;

public sealed class PluginOutlet : ComponentBase, IAsyncDisposable
{
    private readonly List<PluginPageSession> _retired = [];
    private IDisposable? _subscription;
    private PluginPageSession? _session;
    private TaskCompletionSource? _pendingRenderAcknowledgement;
    private bool _notFound;

    [Inject]
    public PluginGenerationManager Generations { get; set; } = null!;

    [Parameter, EditorRequired]
    public string Path { get; set; } = "/";

    protected override void OnInitialized()
    {
        _subscription = Generations.Subscribe(OnSnapshotChangedAsync);
    }

    protected override async Task OnParametersSetAsync()
    {
        await SwitchCoreAsync(
            Generations.Current,
            CancellationToken.None,
            requireRenderAcknowledgement: false);
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (_notFound || _session is null)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "data-plugin-route-not-found", Path);
            builder.AddContent(2, "Plugin page not found.");
            builder.CloseElement();
            return;
        }

        builder.OpenComponent<ZuiView>(0);
        builder.SetKey(_session.Owner.ToString());
        builder.AddAttribute(1, nameof(ZuiView.Compose), (Action<Ui>)_session.Page.Compose);
        builder.AddAttribute(2, nameof(ZuiView.State), _session.Page.State);
        builder.CloseComponent();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        PluginPageSession[] retired = [.. _retired];
        _retired.Clear();
        foreach (PluginPageSession session in retired)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        Interlocked.Exchange(ref _pendingRenderAcknowledgement, null)?.TrySetResult();
    }

    private async ValueTask OnSnapshotChangedAsync(
        PluginRuntimeSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var acknowledgement = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await InvokeAsync(async () =>
        {
            bool changed = await SwitchCoreAsync(
                snapshot,
                cancellationToken,
                requireRenderAcknowledgement: true);
            if (!changed)
            {
                acknowledgement.TrySetResult();
                return;
            }

            _pendingRenderAcknowledgement = acknowledgement;
            StateHasChanged();
        });
        await acknowledgement.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> SwitchCoreAsync(
        PluginRuntimeSnapshot snapshot,
        CancellationToken cancellationToken,
        bool requireRenderAcknowledgement)
    {
        PluginRouteMatch? match = PluginRouteTable.Build(snapshot).Match(Path);
        if (match is null)
        {
            bool changed = !_notFound || _session is not null;
            if (_session is not null)
            {
                _retired.Add(_session);
                _session = null;
            }

            _notFound = true;
            return changed;
        }

        PluginContribution<PluginPageRegistration> registration = match.Registration;
        if (_session is not null &&
            _session.Owner == registration.Owner &&
            _session.RouteId == registration.Value.Descriptor.Id &&
            RouteValuesEqual(_session.RouteValues, match.Values))
        {
            _notFound = false;
            return false;
        }

        if (!snapshot.Fibers.TryGetValue(registration.Owner.EntryId, out PluginFiber? fiber) ||
            fiber.Owner.Generation != registration.Owner.Generation ||
            fiber.State != PluginFiberState.Active)
        {
            throw new InvalidOperationException(
                $"Page '{registration.Value.Descriptor.Id}' points at an inactive plugin generation.");
        }

        PluginGenerationLease lease = fiber.Leases.Acquire(
            PluginLeaseKind.UiSession,
            correlationId: $"route:{registration.Value.Descriptor.Id}");
        PluginPage? page = null;
        try
        {
            page = registration.Value.CreatePage() ??
                   throw new InvalidOperationException("Plugin page factory returned null.");
            await page.SetupAsync(
                    new PageContext(
                        registration.Owner,
                        registration.Value.Descriptor.Id,
                        match.Values,
                        snapshot.Revision,
                        cancellationToken))
                .ConfigureAwait(false);
        }
        catch
        {
            if (page is not null)
            {
                await page.DisposeAsync().ConfigureAwait(false);
            }

            lease.Dispose();
            throw;
        }

        var next = new PluginPageSession(
            registration.Owner,
            registration.Value.Descriptor.Id,
            match.Values,
            page,
            lease);
        if (_session is not null)
        {
            _retired.Add(_session);
        }

        _session = next;
        _notFound = false;
        if (!requireRenderAcknowledgement)
        {
            PluginPageSession[] retired = [.. _retired];
            _retired.Clear();
            foreach (PluginPageSession retiredSession in retired)
            {
                await retiredSession.DisposeAsync().ConfigureAwait(false);
            }
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _subscription?.Dispose();
        _subscription = null;
        Interlocked.Exchange(ref _pendingRenderAcknowledgement, null)?.TrySetCanceled();
        if (_session is not null)
        {
            await _session.DisposeAsync().ConfigureAwait(false);
            _session = null;
        }

        foreach (PluginPageSession retired in _retired)
        {
            await retired.DisposeAsync().ConfigureAwait(false);
        }

        _retired.Clear();
    }

    private static bool RouteValuesEqual(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right) =>
        left.Count == right.Count && left.All(pair =>
            right.TryGetValue(pair.Key, out string? value) &&
            string.Equals(pair.Value, value, StringComparison.Ordinal));

    private sealed record PluginPageSession(
        PluginOwner Owner,
        PluginRouteId RouteId,
        IReadOnlyDictionary<string, string> RouteValues,
        PluginPage Page,
        PluginGenerationLease Lease) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Page.DisposeAsync().ConfigureAwait(false);
            Lease.Dispose();
        }
    }
}
