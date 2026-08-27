using System.Globalization;

namespace Zui.Css;

public enum CssValueKind
{
    Keyword,
    Number,
    Integer,
    Length,
    Percentage,
    Color,
    Time,
    Angle,
    CustomProperty,
    Raw
}

public readonly record struct CssValue
{
    private CssValue(string text, CssValueKind kind, string? unit, bool isUnsafe)
    {
        Text = text;
        Kind = kind;
        Unit = unit;
        IsUnsafe = isUnsafe;
    }

    public string Text { get; }

    public CssValueKind Kind { get; }

    public string? Unit { get; }

    public bool IsUnsafe { get; }

    public static CssValue Keyword(CssKeyword value) =>
        new(value.Value, CssValueKind.Keyword, null, value.IsUnsafe);

    public static CssValue Number(double value) =>
        new(FormatFinite(value), CssValueKind.Number, null, false);

    public static CssValue Integer(int value) =>
        new(value.ToString(CultureInfo.InvariantCulture), CssValueKind.Integer, null, false);

    public static CssValue Length(CssLength value) =>
        new(value.ToString(), CssValueKind.Length, value.Unit.Suffix, false);

    public static CssValue Percentage(double value) =>
        new($"{FormatFinite(value)}%", CssValueKind.Percentage, "%", false);

    public static CssValue Color(CssColor value) =>
        new(value.Value, CssValueKind.Color, null, value.IsUnsafe);

    public static CssValue Time(CssTime value) =>
        new(value.ToString(), CssValueKind.Time, value.Unit, false);

    public static CssValue Angle(CssAngle value) =>
        new(value.ToString(), CssValueKind.Angle, value.Unit, false);

    public static CssValue Variable(CssCustomProperty property, CssValue? fallback = null)
    {
        string text = fallback is null
            ? $"var({property.Value})"
            : $"var({property.Value},{fallback.Value.Text})";
        return new(text, CssValueKind.CustomProperty, null, fallback?.IsUnsafe ?? false);
    }

    public static CssValue RawUnsafe(string value) =>
        new(CssSyntax.ValidateRawValue(value), CssValueKind.Raw, null, true);

    internal CssValueShape Shape => new(Kind, Unit, IsUnsafe);

    internal static string FormatFinite(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "CSS numeric values must be finite.");
        }

        return value.ToString("0.################", CultureInfo.InvariantCulture);
    }

    public override string ToString() => Text;
}

public readonly record struct CssValueShape(CssValueKind Kind, string? Unit, bool IsUnsafe);

public readonly record struct CssKeyword
{
    private CssKeyword(string value, bool isUnsafe)
    {
        if (!CssSyntax.IsIdentifier(value, allowCustomProperty: false))
        {
            throw new ArgumentException($"Invalid CSS keyword '{value}'.", nameof(value));
        }

        Value = value;
        IsUnsafe = isUnsafe;
    }

    public string Value { get; }
    public bool IsUnsafe { get; }

    public static CssKeyword Auto { get; } = Known("auto");
    public static CssKeyword None { get; } = Known("none");
    public static CssKeyword Initial { get; } = Known("initial");
    public static CssKeyword Inherit { get; } = Known("inherit");
    public static CssKeyword Revert { get; } = Known("revert");
    public static CssKeyword Unset { get; } = Known("unset");
    public static CssKeyword Grid { get; } = Known("grid");
    public static CssKeyword Flex { get; } = Known("flex");
    public static CssKeyword Block { get; } = Known("block");
    public static CssKeyword Inline { get; } = Known("inline");
    public static CssKeyword InlineBlock { get; } = Known("inline-block");
    public static CssKeyword InlineFlex { get; } = Known("inline-flex");
    public static CssKeyword Relative { get; } = Known("relative");
    public static CssKeyword Absolute { get; } = Known("absolute");
    public static CssKeyword Fixed { get; } = Known("fixed");
    public static CssKeyword Sticky { get; } = Known("sticky");
    public static CssKeyword Hidden { get; } = Known("hidden");
    public static CssKeyword Visible { get; } = Known("visible");
    public static CssKeyword Pointer { get; } = Known("pointer");
    public static CssKeyword BorderBox { get; } = Known("border-box");
    public static CssKeyword Center { get; } = Known("center");
    public static CssKeyword SpaceBetween { get; } = Known("space-between");
    public static CssKeyword Row { get; } = Known("row");
    public static CssKeyword Column { get; } = Known("column");
    public static CssKeyword Wrap { get; } = Known("wrap");
    public static CssKeyword Nowrap { get; } = Known("nowrap");

    internal static CssKeyword Known(string value) => new(value, false);
    public static CssKeyword Unsafe(string value) => new(value, true);
}
