using Zui.Blazor;
using Zui.Behaviors;
using Zui.Css;
using Zui.Dom;
using Zui.Reactivity;

namespace BlazorHyper.Client.Pages;

[ReactiveState]
public sealed partial class HomeState : ReactiveObject
{
    [ReactiveProperty]
    private int _count;

    [ReactiveProperty]
    private bool _dialogOpen;
}

public static class HomeView
{
    public static void Compose(Ui ui, HomeState state)
    {
        ui.MAIN(main =>
        {
            main.Attributes.Role("main");
            main.Css(css =>
            {
                css.Display.Grid();
                css.MinHeight.Dvh(100);
                css.PlaceItems.Center();
                css.Padding.Rem(2);
                css.Background.Set(CssValue.RawUnsafe(
                    "radial-gradient(circle at top,#24304d 0%,#101522 55%,#080b12 100%)"));
                css.Color.Color(CssColor.Hex(0xf4f7ff));
            });

            main.SECTION(card =>
            {
                card.Css(css =>
                {
                    css.Display.Grid();
                    css.Gap.Rem(1.25);
                    css.MaxWidth.Rem(46);
                    css.Padding.Rem(2.5);
                    css.BorderRadius.Rem(1.25);
                    css.BackgroundColor.Set(CssValue.RawUnsafe("rgb(20 27 45 / 0.88)"));
                    css.BoxShadow.Set(CssValue.RawUnsafe("0 2rem 5rem rgb(0 0 0 / 0.35)"));
                });

                card.H1("BlazorHyper");
                card.P(
                    "纯 C#、细粒度响应、运行时 CSS 与可热替换插件的 Web-first 全栈框架。",
                    paragraph => paragraph.Css(css =>
                    {
                        css.FontSize.Rem(1.1);
                        css.LineHeight.Number(1.7);
                        css.Color.Color(CssColor.Hex(0xbcc8e6));
                    }));

                card.BUTTON("增加计数", button =>
                {
                    button.Attributes.ButtonType(HtmlButtonType.Button);
                    button.OnClick(() => state.Count++);
                    button.Css(css =>
                    {
                        css.Cursor.Pointer();
                        css.Padding.Set(CssValue.RawUnsafe("0.8rem 1.2rem"));
                        css.Border.None();
                        css.BorderRadius.Rem(0.75);
                        css.BackgroundColor.Color(CssColor.Hex(0x6d7cff));
                        css.Color.Color(CssColor.Hex(0xffffff));
                        css.FontWeight.Integer(700);
                    });
                });

                card.INPUT(input =>
                {
                    input.Attributes.Id("behavior-probe");
                    input.Attributes.AriaLabel("Behavior 自动聚焦验证");
                    input.Attributes.Placeholder("Behavior 自动聚焦验证");
                    input.Behavior(
                        ZBuiltInBehaviors.AutoFocus,
                        new ZAutoFocusOptions(SelectAll: true));
                    input.Css(css =>
                    {
                        css.Padding.Rem(0.75);
                        css.BorderRadius.Rem(0.75);
                        css.Border.Set(CssValue.RawUnsafe("1px solid rgb(255 255 255 / 0.2)"));
                        css.BackgroundColor.Set(CssValue.RawUnsafe("rgb(255 255 255 / 0.08)"));
                        css.Color.Color(CssColor.Hex(0xffffff));
                    });
                });

                card.BUTTON("打开 Behavior 对话框", button =>
                {
                    button.Attributes.ButtonType(HtmlButtonType.Button);
                    button.OnClick(() => state.DialogOpen = true);
                });

                card.REACTIVE("counter", region =>
                {
                    region.OUTPUT($"当前计数：{state.Count}", output =>
                    {
                        output.Attributes.AriaLive(AriaLive.Polite);
                        output.Css(css => css.FontWeight.Integer(700));
                    });
                });

                if (state.DialogOpen)
                {
                    card.DIALOG(dialog =>
                    {
                        dialog.Attributes.Set(DomAttributeName.Unsafe("open"), true);
                        dialog.Attributes.AriaLabel("Behavior 生命周期验证");
                        dialog.Attributes.TabIndex(-1);
                        dialog.Behavior(ZBuiltInBehaviors.FocusTrap, new ZFocusTrapOptions());
                        dialog.Behavior(
                            ZBuiltInBehaviors.Portal,
                            new ZPortalOptions());
                        dialog.H2("Behavior 生命周期验证");
                        dialog.BUTTON("关闭", close =>
                        {
                            close.Attributes.ButtonType(HtmlButtonType.Button);
                            close.OnClick(() => state.DialogOpen = false);
                        });
                        dialog.OnKeyDown(args =>
                        {
                            if (StringComparer.Ordinal.Equals(args.Key, "Escape"))
                            {
                                state.DialogOpen = false;
                            }

                            return ValueTask.CompletedTask;
                        });
                    });
                }
            });

        });
    }
}
