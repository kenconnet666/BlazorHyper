using Zui.Blazor;
using Zui.Components;
using Zui.Css;
using Zui.Dom;

namespace BlazorHyper.Web.Components;

internal static class AppShell
{
    public static void Compose(Ui ui, Action<Ui> content)
    {
        ui.MAIN(main =>
        {
            main.Attributes.Role("main");
            main.Css(css =>
            {
                css.Position.Fixed();
                css.Inset.Integer(0);
                css.Overflow.Auto();
                css.Background.Set(CssValue.RawUnsafe(
                    "radial-gradient(circle at top,#24304d 0%,#101522 55%,#080b12 100%)"));
            });
            main.ZThemeProvider(ZTheme.Dark, content, surface => surface.Css(css =>
            {
                css.Display.Grid();
                css.PlaceItems.Center();
                css.MinHeight.Percentage(100);
                css.Width.Percentage(100);
                css.BoxSizing.BorderBox();
                css.Padding.Rem(2);
            }));
        });
    }
}
