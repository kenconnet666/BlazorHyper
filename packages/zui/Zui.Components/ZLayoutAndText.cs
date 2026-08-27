using Zui.Blazor;
using Zui.Css;

namespace Zui.Components;

public enum ZStackDirection { Row, Column }
public enum ZTextTone { Default, Muted, Danger }

public static partial class ZuiComponents
{
    public static void ZBox(
        this Ui ui,
        Action<Ui> content,
        Action<ElementBuilder>? configure = null) => ui.DIV(box =>
    {
        configure?.Invoke(box);
        content(box);
    });

    public static void ZStack(
        this Ui ui,
        Action<Ui> content,
        ZStackDirection direction = ZStackDirection.Column,
        double gapRem = 1,
        Action<ElementBuilder>? configure = null) => ui.DIV(stack =>
    {
        stack.Attributes.Data("z-component", "stack");
        stack.Css(css =>
        {
            css.Display.Flex();
            if (direction == ZStackDirection.Row) css.FlexDirection.Row();
            else css.FlexDirection.Column();
            css.Gap.Rem(gapRem);
        });
        configure?.Invoke(stack);
        content(stack);
    });

    public static void ZRow(
        this Ui ui,
        Action<Ui> content,
        double gapRem = 1,
        Action<ElementBuilder>? configure = null) =>
        ui.ZStack(content, ZStackDirection.Row, gapRem, configure);

    public static void ZColumn(
        this Ui ui,
        Action<Ui> content,
        double gapRem = 1,
        Action<ElementBuilder>? configure = null) =>
        ui.ZStack(content, ZStackDirection.Column, gapRem, configure);

    public static void ZText(
        this Ui ui,
        string? text,
        ZTextTone tone = ZTextTone.Default,
        Action<ElementBuilder>? configure = null) => ui.SPAN(text, element =>
    {
        element.Attributes.Data("z-component", "text");
        element.Css(css =>
        {
            if (tone == ZTextTone.Muted) css.Color.Variable(ZThemeTokens.TextMuted);
            else if (tone == ZTextTone.Danger) css.Color.Variable(ZThemeTokens.Danger);
        });
        configure?.Invoke(element);
    });

    public static void ZHeading(
        this Ui ui,
        string text,
        int level = 2,
        Action<ElementBuilder>? configure = null)
    {
        Action<ElementBuilder> build = heading =>
        {
            heading.Attributes.Data("z-component", "heading");
            heading.Css(css =>
            {
                css.Margin.Set(CssValue.Integer(0));
                css.LineHeight.Number(1.2);
            });
            configure?.Invoke(heading);
        };
        switch (level)
        {
            case 1: ui.H1(text, build); break;
            case 2: ui.H2(text, build); break;
            case 3: ui.H3(text, build); break;
            case 4: ui.H4(text, build); break;
            case 5: ui.H5(text, build); break;
            case 6: ui.H6(text, build); break;
            default: throw new ArgumentOutOfRangeException(nameof(level));
        }
    }
}
