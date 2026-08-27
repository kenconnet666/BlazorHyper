using System.Globalization;

namespace Zui.Css;

public readonly record struct CssLengthUnit(string Suffix)
{
    public static CssLengthUnit Px { get; } = new("px");
    public static CssLengthUnit Rem { get; } = new("rem");
    public static CssLengthUnit Em { get; } = new("em");
    public static CssLengthUnit Vw { get; } = new("vw");
    public static CssLengthUnit Vh { get; } = new("vh");
    public static CssLengthUnit Dvh { get; } = new("dvh");
    public static CssLengthUnit Dvw { get; } = new("dvw");
    public static CssLengthUnit Cqw { get; } = new("cqw");
    public static CssLengthUnit Cqh { get; } = new("cqh");
    public static CssLengthUnit Ch { get; } = new("ch");
    public static CssLengthUnit Ex { get; } = new("ex");
    public static CssLengthUnit Cm { get; } = new("cm");
    public static CssLengthUnit Mm { get; } = new("mm");
    public static CssLengthUnit In { get; } = new("in");
    public static CssLengthUnit Pt { get; } = new("pt");
    public static CssLengthUnit Pc { get; } = new("pc");
}

public readonly record struct CssLength(double Value, CssLengthUnit Unit)
{
    public static CssLength Px(double value) => new(value, CssLengthUnit.Px);
    public static CssLength Rem(double value) => new(value, CssLengthUnit.Rem);
    public static CssLength Em(double value) => new(value, CssLengthUnit.Em);
    public static CssLength Vw(double value) => new(value, CssLengthUnit.Vw);
    public static CssLength Vh(double value) => new(value, CssLengthUnit.Vh);
    public static CssLength Dvh(double value) => new(value, CssLengthUnit.Dvh);
    public static CssLength Dvw(double value) => new(value, CssLengthUnit.Dvw);
    public static CssLength Cqw(double value) => new(value, CssLengthUnit.Cqw);
    public static CssLength Cqh(double value) => new(value, CssLengthUnit.Cqh);

    public override string ToString() => $"{CssValue.FormatFinite(Value)}{Unit.Suffix}";
}

public readonly record struct CssTime(double Value, string Unit)
{
    public static CssTime Milliseconds(double value) => new(value, "ms");
    public static CssTime Seconds(double value) => new(value, "s");
    public override string ToString() => $"{CssValue.FormatFinite(Value)}{Unit}";
}

public readonly record struct CssAngle(double Value, string Unit)
{
    public static CssAngle Degrees(double value) => new(value, "deg");
    public static CssAngle Radians(double value) => new(value, "rad");
    public static CssAngle Turns(double value) => new(value, "turn");
    public override string ToString() => $"{CssValue.FormatFinite(Value)}{Unit}";
}

public readonly record struct CssColor
{
    private CssColor(string value, bool isUnsafe)
    {
        Value = value;
        IsUnsafe = isUnsafe;
    }

    public string Value { get; }
    public bool IsUnsafe { get; }

    public static CssColor Transparent { get; } = new("transparent", false);
    public static CssColor CurrentColor { get; } = new("currentColor", false);

    public static CssColor Hex(uint rgb) => new($"#{rgb & 0xFFFFFF:x6}", false);

    public static CssColor Hex(uint rgb, byte alpha) =>
        new($"#{rgb & 0xFFFFFF:x6}{alpha:x2}", false);

    public static CssColor Rgb(byte red, byte green, byte blue, double alpha = 1)
    {
        if (alpha is < 0 or > 1 || !double.IsFinite(alpha))
        {
            throw new ArgumentOutOfRangeException(nameof(alpha));
        }

        return new(
            $"rgb({red} {green} {blue} / {CssValue.FormatFinite(alpha)})",
            false);
    }

    public static CssColor OkLch(double lightness, double chroma, double hue, double alpha = 1)
    {
        if (!double.IsFinite(lightness) || !double.IsFinite(chroma) || !double.IsFinite(hue) ||
            !double.IsFinite(alpha) || alpha is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(lightness));
        }

        return new(
            FormattableString.Invariant(
                $"oklch({lightness:0.####} {chroma:0.####} {hue:0.####} / {alpha:0.####})"),
            false);
    }

    public static CssColor Unsafe(string value) =>
        new(CssSyntax.ValidateRawValue(value), true);
}
