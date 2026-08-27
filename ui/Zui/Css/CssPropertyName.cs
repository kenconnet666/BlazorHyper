namespace Zui.Css;

public readonly record struct CssPropertyName
{
    private CssPropertyName(string value, bool isUnsafe, bool allowCustomProperty = false)
    {
        if (!CssSyntax.IsIdentifier(value, allowCustomProperty))
        {
            throw new ArgumentException($"Invalid CSS property name '{value}'.", nameof(value));
        }

        Value = value;
        IsUnsafe = isUnsafe;
    }

    public string Value { get; }

    public bool IsUnsafe { get; }

    internal static CssPropertyName Known(string value) => new(value, isUnsafe: false);

    internal static CssPropertyName Custom(CssCustomProperty value) =>
        new(value.Value, isUnsafe: false, allowCustomProperty: true);

    public static CssPropertyName Unsafe(string value) => new(value, isUnsafe: true);

    public override string ToString() => Value;
}

public readonly record struct CssCustomProperty
{
    public CssCustomProperty(string value)
    {
        if (!CssSyntax.IsIdentifier(value, allowCustomProperty: true) || !value.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "A CSS custom property must be a safe identifier beginning with '--'.",
                nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

internal static class CssSyntax
{
    public static bool IsIdentifier(string? value, bool allowCustomProperty)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256)
        {
            return false;
        }

        if (value.StartsWith("--", StringComparison.Ordinal))
        {
            if (!allowCustomProperty || value.Length == 2)
            {
                return false;
            }
        }
        else if (!(char.IsLetter(value[0]) || value[0] is '_' or '-'))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!(char.IsLetterOrDigit(character) || character is '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    public static string ValidateRawValue(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 16_384 || value.Any(static character =>
                char.IsControl(character) || character is ';' or '{' or '}' or '<' or '>'))
        {
            throw new ArgumentException(
                "Raw CSS values cannot contain controls, declarations, blocks, or markup delimiters.",
                nameof(value));
        }

        return value.Trim();
    }
}
