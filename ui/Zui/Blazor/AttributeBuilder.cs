using System.Globalization;
using System.Runtime.CompilerServices;
using Zui.Dom;

namespace Zui.Blazor;

public sealed class AttributeBuilder(ElementBuilder element)
{
    public void Set(
        DomAttributeName name,
        object? value,
        [CallerLineNumber] int line = 0)
    {
        if (name == DomAttributes.Class || name == DomAttributes.Style)
        {
            throw new InvalidOperationException(
                "Use ElementBuilder.Class or ElementBuilder.Css so classes and styles remain owned and inspectable.");
        }

        element.SetAttribute(name, value, line);
    }

    public void Id(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.Id, Required(value, nameof(value)), line);

    public void Role(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.Role, Token(value, nameof(value)), line);

    public void Title(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.Title, value, line);

    public void Lang(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.Lang, Token(value, nameof(value)), line);

    public void TabIndex(int value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.Tabindex, value, line);

    public void Hidden(bool value = true, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.Hidden, value, line);

    public void Disabled(bool value = true, [CallerLineNumber] int line = 0) =>
        Set(DomAttributeName.Unsafe("disabled"), value, line);

    public void Required(bool value = true, [CallerLineNumber] int line = 0) =>
        Set(DomAttributeName.Unsafe("required"), value, line);

    public void ReadOnly(bool value = true, [CallerLineNumber] int line = 0) =>
        Set(DomAttributeName.Unsafe("readonly"), value, line);

    public void Name(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributeName.Unsafe("name"), Required(value, nameof(value)), line);

    public void Value(string? value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributeName.Unsafe("value"), value, line);

    public void Placeholder(string? value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributeName.Unsafe("placeholder"), value, line);

    public void ButtonType(HtmlButtonType value, [CallerLineNumber] int line = 0) =>
        Set(
            DomAttributeName.Unsafe("type"),
            value switch
            {
                HtmlButtonType.Button => "button",
                HtmlButtonType.Submit => "submit",
                HtmlButtonType.Reset => "reset",
                _ => throw new ArgumentOutOfRangeException(nameof(value))
            },
            line);

    public void InputType(HtmlInputType value, [CallerLineNumber] int line = 0) =>
        Set(
            DomAttributeName.Unsafe("type"),
            value.ToString().ToLowerInvariant(),
            line);

    public void AriaLabel(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.AriaLabel, Required(value, nameof(value)), line);

    public void AriaLabelledBy(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.AriaLabelledby, IdReferenceList(value), line);

    public void AriaDescribedBy(string value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.AriaDescribedby, IdReferenceList(value), line);

    public void AriaExpanded(bool value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.AriaExpanded, value ? "true" : "false", line);

    public void AriaSelected(bool value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.AriaSelected, value ? "true" : "false", line);

    public void AriaLive(AriaLive value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.AriaLive, value.ToString().ToLowerInvariant(), line);

    public void AriaValueNow(double value, [CallerLineNumber] int line = 0) =>
        Set(DomAttributes.AriaValuenow, value.ToString(CultureInfo.InvariantCulture), line);

    public void Data(
        string name,
        string? value,
        [CallerLineNumber] int line = 0) =>
        Set(DomAttributeName.Data(name), value, line);

    private static string Required(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value;
    }

    private static string Token(string value, string parameterName)
    {
        Required(value, parameterName);
        if (value.Any(static character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            throw new ArgumentException("A single DOM token is required.", parameterName);
        }

        return value;
    }

    private static string IdReferenceList(string value)
    {
        Required(value, nameof(value));
        string[] identifiers = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (identifiers.Length == 0 || identifiers.Any(static identifier =>
                identifier.Any(static character => char.IsControl(character))))
        {
            throw new ArgumentException("A safe ID reference list is required.", nameof(value));
        }

        return string.Join(' ', identifiers);
    }
}
