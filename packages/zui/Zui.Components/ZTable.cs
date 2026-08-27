using Zui.Blazor;
using Zui.Css;

namespace Zui.Components;

public sealed record ZTableColumn<TRow>(
    string Id,
    string Header,
    Func<TRow, string?> Cell);

public static partial class ZuiComponents
{
    public static void ZTable<TRow>(
        this Ui ui,
        IReadOnlyList<TRow> rows,
        IReadOnlyList<ZTableColumn<TRow>> columns,
        Func<TRow, object> key)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(key);
        ui.DIV(scroller =>
        {
            scroller.Css(css => css.Overflow.Auto());
            scroller.TABLE(table =>
            {
                table.Attributes.Data("z-component", "table");
                table.Css(css =>
                {
                    css.Width.Percentage(100);
                    css.BorderCollapse.Set(CssValue.RawUnsafe("collapse"));
                });
                table.THEAD(head => head.TR(row =>
                {
                    foreach (ZTableColumn<TRow> column in columns)
                    {
                        row.TH(column.Header, cell =>
                        {
                            cell.Attributes.Set(Zui.Dom.DomAttributeName.Data("column"), column.Id);
                            cell.Css(css =>
                            {
                                css.TextAlign.Set(CssValue.RawUnsafe("start"));
                                css.Padding.Rem(0.75);
                                css.BorderBottom.Set(CssValue.RawUnsafe("1px solid rgb(255 255 255 / 0.16)"));
                            });
                        });
                    }
                }));
                table.TBODY(body =>
                {
                    foreach (TRow item in rows)
                    {
                        body.TR(row =>
                        {
                            foreach (ZTableColumn<TRow> column in columns)
                            {
                                row.TD(column.Cell(item), cell => cell.Css(css => css.Padding.Rem(0.75)));
                            }
                        }, new UiKey(key(item)));
                    }
                });
            });
        });
    }
}
