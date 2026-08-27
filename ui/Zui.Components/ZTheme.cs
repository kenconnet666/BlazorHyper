using Zui.Blazor;
using Zui.Css;

namespace Zui.Components;

public sealed record ZTheme(
    CssColor Background,
    CssColor Surface,
    CssColor SurfaceRaised,
    CssColor Text,
    CssColor TextMuted,
    CssColor Primary,
    CssColor OnPrimary,
    CssColor Danger,
    CssLength Radius,
    CssLength Space)
{
    public static ZTheme Dark { get; } = new(
        CssColor.Hex(0x0b1020),
        CssColor.Hex(0x151c31),
        CssColor.Hex(0x202a47),
        CssColor.Hex(0xf5f7ff),
        CssColor.Hex(0xaeb9d6),
        CssColor.Hex(0x7180ff),
        CssColor.Hex(0xffffff),
        CssColor.Hex(0xe05566),
        CssLength.Rem(0.75),
        CssLength.Rem(1));
}

public static class ZThemeTokens
{
    public static CssCustomProperty Background { get; } = new("--z-color-background");
    public static CssCustomProperty Surface { get; } = new("--z-color-surface");
    public static CssCustomProperty SurfaceRaised { get; } = new("--z-color-surface-raised");
    public static CssCustomProperty Text { get; } = new("--z-color-text");
    public static CssCustomProperty TextMuted { get; } = new("--z-color-text-muted");
    public static CssCustomProperty Primary { get; } = new("--z-color-primary");
    public static CssCustomProperty OnPrimary { get; } = new("--z-color-on-primary");
    public static CssCustomProperty Danger { get; } = new("--z-color-danger");
    public static CssCustomProperty Radius { get; } = new("--z-radius");
    public static CssCustomProperty Space { get; } = new("--z-space");
}

public static partial class ZuiComponents
{
    public static void ZThemeProvider(
        this Ui ui,
        ZTheme theme,
        Action<Ui> content,
        Action<ElementBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(content);
        ui.DIV(root =>
        {
            root.Attributes.Data("z-theme", "true");
            root.Css(css =>
            {
                css.CustomProperty(ZThemeTokens.Background, CssValue.Color(theme.Background));
                css.CustomProperty(ZThemeTokens.Surface, CssValue.Color(theme.Surface));
                css.CustomProperty(ZThemeTokens.SurfaceRaised, CssValue.Color(theme.SurfaceRaised));
                css.CustomProperty(ZThemeTokens.Text, CssValue.Color(theme.Text));
                css.CustomProperty(ZThemeTokens.TextMuted, CssValue.Color(theme.TextMuted));
                css.CustomProperty(ZThemeTokens.Primary, CssValue.Color(theme.Primary));
                css.CustomProperty(ZThemeTokens.OnPrimary, CssValue.Color(theme.OnPrimary));
                css.CustomProperty(ZThemeTokens.Danger, CssValue.Color(theme.Danger));
                css.CustomProperty(ZThemeTokens.Radius, CssValue.Length(theme.Radius));
                css.CustomProperty(ZThemeTokens.Space, CssValue.Length(theme.Space));
                css.Color.Variable(ZThemeTokens.Text);
                css.BackgroundColor.Variable(ZThemeTokens.Background);
            });
            configure?.Invoke(root);
            content(root);
        });
    }
}
