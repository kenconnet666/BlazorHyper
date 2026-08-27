using Zui.Blazor;
using Zui.Css;
using Zui.Dom;

namespace Zui.Components;

public enum ZButtonVariant { Primary, Secondary, Danger, Ghost }

public sealed class ZCardBuilder(ElementBuilder root)
{
    public ElementBuilder Root { get; } = root;

    public void Header(Action<Ui> content, Action<ElementBuilder>? configure = null) =>
        Root.HEADER(header =>
        {
            header.Attributes.Data("z-part", "header");
            configure?.Invoke(header);
            content(header);
        });

    public void Body(Action<Ui> content, Action<ElementBuilder>? configure = null) =>
        Root.DIV(body =>
        {
            body.Attributes.Data("z-part", "body");
            configure?.Invoke(body);
            content(body);
        });

    public void Footer(Action<Ui> content, Action<ElementBuilder>? configure = null) =>
        Root.FOOTER(footer =>
        {
            footer.Attributes.Data("z-part", "footer");
            configure?.Invoke(footer);
            content(footer);
        });
}

public sealed class ZButtonBuilder(ElementBuilder root)
{
    public ElementBuilder Root { get; } = root;
    public ZButtonVariant Variant { get; set; } = ZButtonVariant.Primary;
    public bool Disabled { get; set; }
    public Func<ValueTask>? Click { get; set; }
}

public enum ZIconName { Check, Close, Info, Warning }

public static partial class ZuiComponents
{
    public static void ZCard(this Ui ui, Action<ZCardBuilder> compose) => ui.SECTION(root =>
    {
        root.Attributes.Data("z-component", "card");
        root.Css(css =>
        {
            css.Display.Grid();
            css.Gap.Rem(1);
            css.Padding.Rem(1.25);
            css.BorderRadius.Variable(ZThemeTokens.Radius);
            css.BackgroundColor.Variable(ZThemeTokens.Surface);
            css.BoxShadow.Set(CssValue.RawUnsafe("0 1rem 2.5rem rgb(0 0 0 / 0.18)"));
        });
        compose(new ZCardBuilder(root));
    });

    public static void ZButton(
        this Ui ui,
        string text,
        Action<ZButtonBuilder>? configure = null)
    {
        ui.BUTTON(text, root =>
        {
            var button = new ZButtonBuilder(root);
            configure?.Invoke(button);
            root.Attributes.Data("z-component", "button");
            root.Attributes.ButtonType(HtmlButtonType.Button);
            root.Attributes.Disabled(button.Disabled);
            root.Css(css =>
            {
                css.Display.Keyword(CssKeyword.InlineFlex);
                css.AlignItems.Center();
                css.JustifyContent.Center();
                css.Gap.Rem(0.5);
                css.Padding.Set(CssValue.RawUnsafe("0.7rem 1rem"));
                css.Border.None();
                css.BorderRadius.Variable(ZThemeTokens.Radius);
                css.FontWeight.Integer(700);
                css.Cursor.Pointer();
                switch (button.Variant)
                {
                    case ZButtonVariant.Primary:
                        css.BackgroundColor.Variable(ZThemeTokens.Primary);
                        css.Color.Variable(ZThemeTokens.OnPrimary);
                        break;
                    case ZButtonVariant.Secondary:
                        css.BackgroundColor.Variable(ZThemeTokens.SurfaceRaised);
                        css.Color.Variable(ZThemeTokens.Text);
                        break;
                    case ZButtonVariant.Danger:
                        css.BackgroundColor.Variable(ZThemeTokens.Danger);
                        css.Color.Variable(ZThemeTokens.OnPrimary);
                        break;
                    case ZButtonVariant.Ghost:
                        css.BackgroundColor.Color(CssColor.Transparent);
                        css.Color.Variable(ZThemeTokens.Text);
                        break;
                }

                css.Hover(hover => hover.Filter.Set(CssValue.RawUnsafe("brightness(1.08)")));
                css.Selector(CssSelector.Disabled, disabled => disabled.Opacity.Number(0.5));
            });
            if (button.Click is not null)
            {
                root.OnClick(_ => button.Click());
            }
        });
    }

    public static void ZIcon(
        this Ui ui,
        ZIconName icon,
        string accessibleLabel,
        double sizeRem = 1.25)
    {
        string path = icon switch
        {
            ZIconName.Check => "M4 12l5 5L20 6",
            ZIconName.Close => "M6 6l12 12M18 6L6 18",
            ZIconName.Info => "M12 17v-6M12 7h.01",
            ZIconName.Warning => "M12 4L3 20h18L12 4zm0 6v4m0 3h.01",
            _ => throw new ArgumentOutOfRangeException(nameof(icon))
        };
        ui.SVG(svg =>
        {
            svg.Attributes.AriaLabel(accessibleLabel);
            svg.Attributes.Set(DomAttributeName.Unsafe("viewBox"), "0 0 24 24");
            svg.Css(css =>
            {
                css.Width.Rem(sizeRem);
                css.Height.Rem(sizeRem);
                css.Fill.None();
                css.Stroke.Color(CssColor.CurrentColor);
                css.StrokeWidth.Number(2);
            });
            svg.PATH(node =>
            {
                node.Attributes.Set(DomAttributeName.Unsafe("d"), path);
                node.Attributes.Set(DomAttributeName.Unsafe("stroke-linecap"), "round");
                node.Attributes.Set(DomAttributeName.Unsafe("stroke-linejoin"), "round");
            });
        });
    }
}
