using Zui.Blazor;
using Zui.Behaviors;
using Zui.Css;
using Zui.Dom;

namespace Zui.Components;

public sealed class ZTextFieldBuilder
{
    public string Label { get; set; } = string.Empty;
    public string? Placeholder { get; set; }
    public string? Description { get; set; }
    public string? Error { get; set; }
    public bool Disabled { get; set; }
    public bool Required { get; set; }
    public bool AutoFocus { get; set; }
    public bool SelectAllOnFocus { get; set; }
    public Func<string?> Get { get; set; } = static () => string.Empty;
    public Action<string?> Set { get; set; } = static _ => { };
}

public sealed class ZFormBuilder(ElementBuilder root)
{
    public ElementBuilder Root { get; } = root;
    public Func<ValueTask>? Submit { get; set; }
}

public static partial class ZuiComponents
{
    public static void ZTextField(
        this Ui ui,
        string id,
        Action<ZTextFieldBuilder> configure)
    {
        var field = new ZTextFieldBuilder();
        configure(field);
        ui.DIV(root =>
        {
            root.Attributes.Data("z-component", "text-field");
            root.Css(css =>
            {
                css.Display.Grid();
                css.Gap.Rem(0.4);
            });
            root.LABEL(field.Label, label =>
            {
                label.Attributes.Set(DomAttributeName.Unsafe("for"), id);
                label.Css(css => css.FontWeight.Integer(700));
            });
            root.INPUT(input =>
            {
                input.Attributes.Id(id);
                input.Attributes.InputType(HtmlInputType.Text);
                input.Attributes.Value(field.Get());
                input.Attributes.Placeholder(field.Placeholder);
                input.Attributes.Disabled(field.Disabled);
                input.Attributes.Required(field.Required);
                if (field.AutoFocus)
                {
                    input.Behavior(
                        ZBuiltInBehaviors.AutoFocus,
                        new ZAutoFocusOptions(field.SelectAllOnFocus));
                }
                if (field.Error is not null)
                {
                    input.Attributes.Set(DomAttributes.AriaInvalid, "true");
                    input.Attributes.AriaDescribedBy($"{id}-error");
                }
                else if (field.Description is not null)
                {
                    input.Attributes.AriaDescribedBy($"{id}-description");
                }

                input.OnInput(value =>
                {
                    field.Set(value);
                    return ValueTask.CompletedTask;
                });
                input.Css(css =>
                {
                    css.Width.Percentage(100);
                    css.BoxSizing.BorderBox();
                    css.Padding.Set(CssValue.RawUnsafe("0.7rem 0.8rem"));
                    css.Border.Set(CssValue.RawUnsafe("1px solid rgb(255 255 255 / 0.18)"));
                    css.BorderRadius.Variable(ZThemeTokens.Radius);
                    css.BackgroundColor.Variable(ZThemeTokens.SurfaceRaised);
                    css.Color.Variable(ZThemeTokens.Text);
                });
            });
            if (field.Description is not null)
            {
                root.SMALL(field.Description, description =>
                {
                    description.Attributes.Id($"{id}-description");
                    description.Css(css => css.Color.Variable(ZThemeTokens.TextMuted));
                });
            }

            if (field.Error is not null)
            {
                root.SMALL(field.Error, error =>
                {
                    error.Attributes.Id($"{id}-error");
                    error.Attributes.Role("alert");
                    error.Css(css => css.Color.Variable(ZThemeTokens.Danger));
                });
            }
        });
    }

    public static void ZForm(
        this Ui ui,
        Action<Ui> content,
        Action<ZFormBuilder>? configure = null) => ui.FORM(root =>
    {
        root.Attributes.Data("z-component", "form");
        var form = new ZFormBuilder(root);
        configure?.Invoke(form);
        if (form.Submit is not null) root.OnSubmit(form.Submit);
        root.Css(css =>
        {
            css.Display.Grid();
            css.Gap.Rem(1);
        });
        content(root);
    });

    public static void ZDialog(
        this Ui ui,
        string title,
        bool open,
        Action<Ui> content,
        Action<ElementBuilder>? configure = null,
        Func<ValueTask>? dismiss = null,
        bool useTopLayer = true) => ui.DIALOG(dialog =>
    {
        dialog.Attributes.Data("z-component", "dialog");
        // The browser behavior owns the open state for Top Layer dialogs. Emitting
        // the attribute as well would let Blazor and showModal()/close() mutate the
        // same state independently, which can desynchronize the interactive DOM.
        dialog.Attributes.Set(DomAttributeName.Unsafe("open"), open && !useTopLayer);
        dialog.Attributes.AriaLabel(title);
        dialog.Attributes.TabIndex(-1);
        dialog.Behavior(ZBuiltInBehaviors.FocusTrap, new ZFocusTrapOptions());
        if (open && useTopLayer)
        {
            dialog.Behavior(ZBuiltInBehaviors.Portal, new ZPortalOptions());
        }
        if (dismiss is not null)
        {
            dialog.OnKeyDown(args =>
                StringComparer.Ordinal.Equals(args.Key, "Escape")
                    ? dismiss()
                    : ValueTask.CompletedTask);
        }
        dialog.Css(css =>
        {
            css.Border.None();
            css.BorderRadius.Variable(ZThemeTokens.Radius);
            css.Padding.Rem(1.5);
            css.BackgroundColor.Variable(ZThemeTokens.Surface);
            css.Color.Variable(ZThemeTokens.Text);
            css.MaxWidth.Set(CssValue.RawUnsafe("min(36rem,calc(100vw - 2rem))"));
        });
        configure?.Invoke(dialog);
        dialog.ZHeading(title, 2);
        content(dialog);
    });

    public static void ZToast(
        this Ui ui,
        string message,
        ZTextTone tone = ZTextTone.Default) => ui.DIV(toast =>
    {
        toast.Attributes.Data("z-component", "toast");
        toast.Attributes.Role(tone == ZTextTone.Danger ? "alert" : "status");
        toast.Attributes.AriaLive(tone == ZTextTone.Danger ? AriaLive.Assertive : AriaLive.Polite);
        toast.Css(css =>
        {
            css.Padding.Rem(1);
            css.BorderRadius.Variable(ZThemeTokens.Radius);
            css.BackgroundColor.Variable(
                tone == ZTextTone.Danger ? ZThemeTokens.Danger : ZThemeTokens.SurfaceRaised);
            css.Color.Variable(ZThemeTokens.Text);
        });
        toast.TEXT(message);
    });
}
