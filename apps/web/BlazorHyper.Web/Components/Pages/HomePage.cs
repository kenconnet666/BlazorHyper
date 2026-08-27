using ZFramework.Web;
using Zui.Blazor;
using Zui.Components;
using Zui.Css;
using Zui.Dom;
using Zui.Reactivity;

namespace BlazorHyper.Web.Components.Pages;

[ReactiveState]
public sealed partial class HomeState : ReactiveObject
{
    [ReactiveProperty] private int _count;
    [ReactiveProperty] private string _probeText = string.Empty;
    [ReactiveProperty] private bool _dialogOpen;
}

[ZRoute("/", Title = "BlazorHyper")]
public sealed class HomePage : IZRoutePage<HomeState>
{
    public HomeState CreateState(ZRoutePageContext context) => new();

    public void Compose(Ui ui, HomeState state) => AppShell.Compose(ui, canvas =>
    {
        canvas.ZCard(card =>
        {
            card.Root.Css(css =>
            {
                css.Width.Percentage(100);
                css.MaxWidth.Rem(46);
                css.Padding.Rem(2.25);
            });
            card.Header(header => header.ZColumn(title =>
            {
                title.ZHeading("BlazorHyper", level: 1);
                title.ZText(
                    "纯 C#、细粒度响应、运行时 CSS 与可热替换插件的 Web-first 全栈框架。",
                    ZTextTone.Muted,
                    text => text.Css(css =>
                    {
                        css.FontSize.Rem(1.1);
                        css.LineHeight.Number(1.7);
                    }));
            }, gapRem: 0.75));
            card.Body(body => body.ZColumn(column =>
            {
                column.ZTextField("behavior-probe", field =>
                {
                    field.Label = "响应式输入";
                    field.Placeholder = "直接绑定普通 C# 属性";
                    field.Description = "输入、组件、Behavior 与运行时 CSS 共用同一渲染树。";
                    field.AutoFocus = true;
                    field.SelectAllOnFocus = true;
                    field.Get = () => state.ProbeText;
                    field.Set = value => state.ProbeText = value ?? string.Empty;
                });
                column.ZRow(actions =>
                {
                    actions.ZButton("增加计数", button => button.Click = () =>
                    {
                        state.Count++;
                        return ValueTask.CompletedTask;
                    });
                    actions.ZButton("打开对话框", button =>
                    {
                        button.Variant = ZButtonVariant.Secondary;
                        button.Click = () =>
                        {
                            state.DialogOpen = true;
                            return ValueTask.CompletedTask;
                        };
                    });
                }, configure: row => row.Css(css => css.FlexWrap.Wrap()));
                column.REACTIVE("counter", region =>
                    region.ZText($"当前计数：{state.Count}", configure: output =>
                    {
                        output.Attributes.Role("status");
                        output.Attributes.AriaLive(AriaLive.Polite);
                        output.Css(css => css.FontWeight.Integer(700));
                    }));
            }, gapRem: 1.25));
            card.Footer(footer => footer.ZText(
                "本页没有应用级 CSS 或 JavaScript；样式由 C# CSS DSL 在运行时生成。",
                ZTextTone.Muted));
        });

        if (state.DialogOpen)
        {
            canvas.ZDialog(
                "Behavior 生命周期验证",
                open: true,
                content: dialog => dialog.ZButton("关闭", button => button.Click = () =>
                {
                    state.DialogOpen = false;
                    return ValueTask.CompletedTask;
                }),
                dismiss: () =>
                {
                    state.DialogOpen = false;
                    return ValueTask.CompletedTask;
                });
        }
    });
}
