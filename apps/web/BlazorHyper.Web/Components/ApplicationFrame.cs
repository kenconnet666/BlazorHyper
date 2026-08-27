using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using ZFramework.Abstractions;
using ZFramework.Plugins;
using ZFramework.Web;
using Zui.Blazor;
using Zui.Components;
using Zui.Css;
using Zui.Dom;

namespace BlazorHyper.Web.Components;

public sealed class ApplicationFrame : ComponentBase, IAsyncDisposable
{
    private readonly Action<Ui> _compose;
    private IDisposable? _generationSubscription;
    private IReadOnlyList<PluginContribution<PluginNavigationItem>> _navigation = [];
    private long _navigationRevision = -1;

    public ApplicationFrame()
    {
        _compose = Compose;
    }

    [Inject]
    public PluginGenerationManager Generations { get; set; } = null!;

    [Inject]
    public AuthenticationStateProvider Authentication { get; set; } = null!;

    [Inject]
    public IPluginAuthorizationService Authorization { get; set; } = null!;

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    protected override async Task OnInitializedAsync()
    {
        _generationSubscription = Generations.Subscribe(OnGenerationChangedAsync);
        Authentication.AuthenticationStateChanged += OnAuthenticationStateChanged;
        await RefreshNavigationAsync(Generations.Current, CancellationToken.None);
    }

    protected override void BuildRenderTree(
        Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
    {
        builder.OpenComponent<ZuiView>(0);
        builder.AddAttribute(1, nameof(ZuiView.Compose), _compose);
        builder.CloseComponent();
    }

    private ValueTask OnGenerationChangedAsync(
        PluginRuntimeSnapshot snapshot,
        CancellationToken cancellationToken) =>
        new(InvokeAsync(() => RefreshNavigationAsync(snapshot, cancellationToken).AsTask()));

    private void OnAuthenticationStateChanged(Task<AuthenticationState> authenticationState)
    {
        _ = InvokeAsync(async () =>
        {
            await authenticationState;
            await RefreshNavigationAsync(Generations.Current, CancellationToken.None);
        });
    }

    private async ValueTask RefreshNavigationAsync(
        PluginRuntimeSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        ClaimsPrincipal principal =
            (await Authentication.GetAuthenticationStateAsync()).User;
        IReadOnlyList<PluginContribution<PluginNavigationItem>> visible =
            await PluginShellContributions.VisibleNavigationAsync(
                    snapshot,
                    principal,
                    Authorization,
                    cancellationToken);
        if (snapshot.Revision < _navigationRevision)
        {
            return;
        }

        _navigationRevision = snapshot.Revision;
        _navigation = visible;
        StateHasChanged();
    }

    private void Compose(Ui ui)
    {
        ui.ZThemeProvider(ZTheme.Dark, root =>
        {
            root.DIV(layout =>
            {
                layout.Css(css =>
                {
                    css.Display.Grid();
                    css.GridTemplateColumns.Set(CssValue.RawUnsafe("15rem minmax(0,1fr)"));
                    css.MinHeight.Percentage(100);
                });
                layout.NAV(navigation =>
                {
                    navigation.Attributes.AriaLabel("Primary");
                    navigation.Css(css =>
                    {
                        css.Display.Flex();
                        css.FlexDirection.Column();
                        css.Gap.Rem(0.5);
                        css.Padding.Rem(1.25);
                        css.BackgroundColor.Variable(ZThemeTokens.Surface);
                        css.BorderRight.Set(CssValue.RawUnsafe("1px solid rgb(255 255 255 / 0.1)"));
                    });
                    AddNavigationLink(navigation, "BlazorHyper", "/", prominent: true);
                    foreach (PluginContribution<PluginNavigationItem> item in _navigation)
                    {
                        AddNavigationLink(
                            navigation,
                            item.Value.Label,
                            item.Value.Path,
                            prominent: false);
                    }
                });
                layout.MAIN(content =>
                {
                    content.Css(css =>
                    {
                        css.MinWidth.Integer(0);
                        css.Padding.Rem(2);
                        css.Overflow.Auto();
                    });
                    if (ChildContent is not null)
                    {
                        content.FRAGMENT(ChildContent);
                    }
                });
            });
        }, root => root.Css(css =>
        {
            css.Position.Fixed();
            css.Inset.Integer(0);
            css.Overflow.Auto();
            css.Background.Set(CssValue.RawUnsafe(
                "radial-gradient(circle at top,#24304d 0%,#101522 55%,#080b12 100%)"));
        }));
    }

    private static void AddNavigationLink(
        Ui ui,
        string label,
        string path,
        bool prominent)
    {
        ui.A(label, link =>
        {
            link.Attributes.Set(DomAttributeName.Unsafe("href"), path);
            link.Css(css =>
            {
                css.Display.Keyword(CssKeyword.Block);
                css.Padding.Set(CssValue.RawUnsafe("0.65rem 0.75rem"));
                css.BorderRadius.Variable(ZThemeTokens.Radius);
                css.Color.Variable(ZThemeTokens.Text);
                css.TextDecoration.None();
                css.FontWeight.Integer(prominent ? 800 : 600);
                css.Hover(hover => hover.BackgroundColor.Variable(ZThemeTokens.SurfaceRaised));
            });
        });
    }

    public ValueTask DisposeAsync()
    {
        Authentication.AuthenticationStateChanged -= OnAuthenticationStateChanged;
        _generationSubscription?.Dispose();
        _generationSubscription = null;
        return ValueTask.CompletedTask;
    }
}
