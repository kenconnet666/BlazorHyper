using Zui.Blazor;
using Zui.Components;
using Zui.Css;
using Zui.Dom;

namespace BlazorHyper.Web.Components.Pages;

internal static class StatusView
{
    public static void Compose(Ui ui, string title, string detail, string? requestId = null) =>
        AppShell.Compose(ui, canvas => canvas.ZCard(card =>
        {
            card.Root.Css(css =>
            {
                css.Width.Percentage(100);
                css.MaxWidth.Rem(38);
            });
            card.Header(header => header.ZHeading(title, level: 1));
            card.Body(body => body.ZColumn(content =>
            {
                content.ZText(detail, ZTextTone.Muted);
                if (requestId is not null)
                {
                    content.ZText($"请求 ID：{requestId}", ZTextTone.Muted);
                }
                content.A("返回首页", link =>
                    link.Attributes.Set(DomAttributeName.Unsafe("href"), "/"));
            }));
        }));
}
