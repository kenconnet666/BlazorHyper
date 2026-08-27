using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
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
    private AuthenticationStateProvider? _authentication;
    private bool _notFound;
    private bool _forbidden;

    [Inject]
    public PluginGenerationManager Generations { get; set; } = null!;

    [Inject]
    public IServiceProvider Services { get; set; } = null!;

    [Inject]
    public IZuiRenderOptionsProvider RenderOptionsProvider { get; set; } = null!;

    [CascadingParameter]
    public ZuiRenderOptions? AmbientRenderOptions { get; set; }

    [Parameter, EditorRequired]
    public string Path { get; set; } = "/";

    protected override void OnInitialized()
    {
        if (RendererInfo.IsInteractive)
        {
            _subscription = Generations.Subscribe(OnSnapshotChangedAsync);
        }
        _authentication = Services.GetService<AuthenticationStateProvider>();
        if (_authentication is not null)
        {
            _authentication.AuthenticationStateChanged += OnAuthenticationStateChanged;
        }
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
        if (_forbidden)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "role", "alert");
            builder.AddAttribute(2, "data-plugin-route-forbidden", Path);
            builder.AddContent(3, "You do not have permission to view this plugin page.");
            builder.CloseElement();
            return;
        }

        if (_notFound || _session is null)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "data-plugin-route-not-found", Path);
            builder.AddContent(2, "Plugin page not found.");
            builder.CloseElement();
            return;
        }

        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "data-plugin-entry", _session.Owner.EntryId.Value);
        builder.AddAttribute(2, "data-plugin-generation", _session.Owner.Generation.Value);
        builder.AddAttribute(3, "data-plugin-route", _session.RouteId.Value);
        builder.OpenComponent<ZuiView>(4);
        builder.SetKey(_session.Owner.ToString());
        builder.AddAttribute(5, nameof(ZuiView.Compose), (Action<Ui>)_session.Page.Compose);
        builder.AddAttribute(6, nameof(ZuiView.State), _session.Page.State);
        builder.AddAttribute(7, nameof(ZuiView.Options), _session.RenderOptions);
        builder.CloseComponent();
        builder.CloseElement();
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
            _forbidden = false;
            return changed;
        }

        PluginContribution<PluginPageRegistration> registration = match.Registration;
        ClaimsPrincipal principal = await GetPrincipalAsync().ConfigureAwait(false);
        IPluginAuthorizationService authorization = Services.GetRequiredService<IPluginAuthorizationService>();
        if (!await authorization.AuthorizeAsync(
                principal,
                registration.Value.Descriptor.RequiredPermissions,
                cancellationToken).ConfigureAwait(false))
        {
            bool changed = !_forbidden || _session is not null;
            if (_session is not null)
            {
                _retired.Add(_session);
                _session = null;
            }
            _notFound = false;
            _forbidden = true;
            return changed;
        }

        if (_session is not null &&
            _session.Owner == registration.Owner &&
            _session.RouteId == registration.Value.Descriptor.Id &&
            RouteValuesEqual(_session.RouteValues, match.Values))
        {
            _notFound = false;
            _forbidden = false;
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
            lease,
            (AmbientRenderOptions ?? RenderOptionsProvider.GetOptions()) with
            {
                PluginEntry = registration.Owner.EntryId.Value,
                PluginGeneration = registration.Owner.Generation.Value,
                Page = registration.Value.Descriptor.Id.Value
            });
        if (_session is not null)
        {
            _retired.Add(_session);
        }

        _session = next;
        _notFound = false;
        _forbidden = false;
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

    private async ValueTask<ClaimsPrincipal> GetPrincipalAsync()
    {
        AuthenticationStateProvider? provider = Services.GetService<AuthenticationStateProvider>();
        return provider is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : (await provider.GetAuthenticationStateAsync().ConfigureAwait(false)).User;
    }

    private void OnAuthenticationStateChanged(Task<AuthenticationState> stateTask)
    {
        _ = InvokeAsync(async () =>
        {
            await stateTask;
            await SwitchCoreAsync(
                Generations.Current,
                CancellationToken.None,
                requireRenderAcknowledgement: true);
            StateHasChanged();
        });
    }

    public async ValueTask DisposeAsync()
    {
        _subscription?.Dispose();
        _subscription = null;
        if (_authentication is not null)
        {
            _authentication.AuthenticationStateChanged -= OnAuthenticationStateChanged;
            _authentication = null;
        }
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
        PluginGenerationLease Lease,
        ZuiRenderOptions RenderOptions) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Page.DisposeAsync().ConfigureAwait(false);
            Lease.Dispose();
        }
    }
}
