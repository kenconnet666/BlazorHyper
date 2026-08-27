using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Zui.Reactivity;

namespace Zui.Blazor;

#pragma warning disable ASP0006 // Region parameter sequences are stable offsets from the generated caller line.

public sealed class ReactiveRegion : ComponentBase, IAsyncDisposable
{
    private UiRenderSession? _session;
    private ReactiveReaction? _reaction;

    [Parameter, EditorRequired]
    public string RegionId { get; set; } = string.Empty;

    [Parameter, EditorRequired]
    public Action<Ui> Compose { get; set; } = null!;

    [Parameter, EditorRequired]
    public UiRenderSession ParentSession { get; set; } = null!;

    [Parameter, EditorRequired]
    public string ParentNode { get; set; } = string.Empty;

    protected override void OnInitialized()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(RegionId);
        ArgumentNullException.ThrowIfNull(Compose);
        ArgumentNullException.ThrowIfNull(ParentSession);

        _session = new UiRenderSession(
            ParentSession.CssRegistry,
            ParentSession.ReactiveRuntime,
            ParentSession.CssBrowserBridge,
            ParentSession.BehaviorBrowserBridge,
            ParentSession.BehaviorRegistry,
            DispatchAsync,
            ParentSession.Options,
            $"{ParentSession.Id}:region:{RegionId}");
        _reaction = ParentSession.ReactiveRuntime.CreateReaction(
            $"region:{_session.Id}",
            () => new ValueTask(InvokeAsync(StateHasChanged)),
            _session.Id);
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        UiRenderSession session = _session ??
            throw new InvalidOperationException("The reactive region has not been initialized.");
        ReactiveReaction reaction = _reaction ??
            throw new InvalidOperationException("The reactive region reaction has not been initialized.");

        session.BeginRender();
        try
        {
            reaction.Track(() => Compose(new Ui(builder, this, session, $"{ParentNode}:region:{RegionId}")));
        }
        finally
        {
            session.EndRender();
        }

        string stylesheet = session.GetStylesheet();
        if (stylesheet.Length != 0)
        {
            if (session.Options.Css.CspMode == Zui.Css.CssCspMode.Strict &&
                string.IsNullOrWhiteSpace(session.Options.StyleNonce))
            {
                throw new InvalidOperationException(
                    "Strict runtime CSS requires a per-response style nonce for SSR output.");
            }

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
            await ParentSession.CssBrowserBridge.InitializeAsync().ConfigureAwait(false);
        }
    }

    private ValueTask DispatchAsync(Func<ValueTask> work) =>
        new(InvokeAsync(() => work().AsTask()));

    public async ValueTask DisposeAsync()
    {
        _reaction?.Dispose();
        _reaction = null;
        if (_session is not null) await _session.DisposeAsync().ConfigureAwait(false);
        _session = null;
    }
}

#pragma warning restore ASP0006
