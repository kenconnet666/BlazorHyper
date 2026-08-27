using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Zui.Css;
using Zui.Behaviors;
using Zui.Reactivity;

namespace Zui.Blazor;

#pragma warning disable ASP0006 // The stable host reserves fixed high sequence literals for its stylesheet tail.

public sealed class ZuiView : ComponentBase, IAsyncDisposable
{
    private UiRenderSession? _session;
    private ReactiveReaction? _renderReaction;
    private ReactiveObject? _attachedState;
    private IDisposable? _metadataSubscription;
    private IDisposable? _diagnosticsSubscription;

    [Inject]
    public CssRegistry CssRegistry { get; set; } = null!;

    [Inject]
    public ReactiveRuntime ReactiveRuntime { get; set; } = null!;

    [Inject]
    public ICssBrowserBridge CssBrowserBridge { get; set; } = null!;

    [Inject]
    public IBehaviorBrowserBridge BehaviorBrowserBridge { get; set; } = null!;

    [Inject]
    public ZBehaviorRegistry BehaviorRegistry { get; set; } = null!;

    [Inject]
    public ZuiDiagnosticsRegistry DiagnosticsRegistry { get; set; } = null!;

    [Inject]
    public IZuiRenderOptionsProvider RenderOptionsProvider { get; set; } = null!;

    [Parameter, EditorRequired]
    public Action<Ui> Compose { get; set; } = null!;

    [Parameter]
    public ReactiveObject? State { get; set; }

    [Parameter]
    public ZuiRenderOptions? Options { get; set; }

    [CascadingParameter]
    public ZuiRenderOptions? AmbientOptions { get; set; }

    protected override void OnInitialized()
    {
        _session = new UiRenderSession(
            CssRegistry,
            ReactiveRuntime,
            CssBrowserBridge,
            BehaviorBrowserBridge,
            BehaviorRegistry,
            DispatchAsync,
            Options ?? AmbientOptions ?? RenderOptionsProvider.GetOptions());
        _diagnosticsSubscription = DiagnosticsRegistry.Register(
            _session.Id,
            CssRegistry,
            ReactiveRuntime);
        _renderReaction = ReactiveRuntime.CreateReaction(
            $"view:{_session.Id}",
            () => new ValueTask(InvokeAsync(StateHasChanged)),
            _session.Id);
        _metadataSubscription = ZuiMetadataUpdateHandler.Subscribe(
            updatedTypes =>
            {
                _ = InvokeAsync(StateHasChanged);
            });
    }

    protected override void OnParametersSet()
    {
        ArgumentNullException.ThrowIfNull(Compose);
        if (ReferenceEquals(_attachedState, State))
        {
            return;
        }

        _attachedState?.Detach(ReactiveRuntime);
        _attachedState = State;
        _attachedState?.Attach(ReactiveRuntime);
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        UiRenderSession session = _session ??
            throw new InvalidOperationException("The UI render session has not been initialized.");
        ReactiveReaction reaction = _renderReaction ??
            throw new InvalidOperationException("The UI render reaction has not been initialized.");

        session.BeginRender();
        try
        {
            reaction.Track(() => Compose(new Ui(builder, this, session)));
        }
        finally
        {
            session.EndRender();
        }

        string stylesheet = session.GetStylesheet();
        if (stylesheet.Length != 0)
        {
            EnsureStrictCspNonce(session);
            builder.OpenElement(1_000_000, "style");
            builder.AddAttribute(1_000_001, "data-zui-runtime", session.Id);
            if (session.Options.StyleNonce is not null)
            {
                builder.AddAttribute(1_000_002, "nonce", session.Options.StyleNonce);
            }

            builder.AddMarkupContent(1_000_003, stylesheet);
            builder.CloseElement();
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_session is not null)
        {
            await _session.SyncBrowserAsync().ConfigureAwait(false);
        }

        if (firstRender)
        {
            await CssBrowserBridge.InitializeAsync().ConfigureAwait(false);
        }
    }

    private ValueTask DispatchAsync(Func<ValueTask> work) =>
        new(InvokeAsync(() => work().AsTask()));

    private static void EnsureStrictCspNonce(UiRenderSession session)
    {
        if (session.Options.Css.CspMode == CssCspMode.Strict &&
            string.IsNullOrWhiteSpace(session.Options.StyleNonce))
        {
            throw new InvalidOperationException(
                "Strict runtime CSS requires a per-response style nonce for SSR output.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        _diagnosticsSubscription?.Dispose();
        _diagnosticsSubscription = null;
        _attachedState?.Detach(ReactiveRuntime);
        _attachedState = null;
        _renderReaction?.Dispose();
        _renderReaction = null;
        if (_session is not null) await _session.DisposeAsync().ConfigureAwait(false);
        _session = null;
        _metadataSubscription?.Dispose();
        _metadataSubscription = null;
    }
}

#pragma warning restore ASP0006
