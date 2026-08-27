namespace Zui.Css;

public readonly record struct CssSelector
{
    private CssSelector(string value, bool isUnsafe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 2_048 || value.Any(static character =>
                char.IsControl(character) || character is '{' or '}' or '<' or '>' or ';'))
        {
            throw new ArgumentException("Invalid CSS selector.", nameof(value));
        }

        Value = value;
        IsUnsafe = isUnsafe;
    }

    public string Value { get; }
    public bool IsUnsafe { get; }

    public static CssSelector Hover { get; } = new("&:hover", false);
    public static CssSelector Focus { get; } = new("&:focus", false);
    public static CssSelector FocusVisible { get; } = new("&:focus-visible", false);
    public static CssSelector Disabled { get; } = new("&:disabled", false);
    public static CssSelector Before { get; } = new("&::before", false);
    public static CssSelector After { get; } = new("&::after", false);

    public static CssSelector ChildClass(string className)
    {
        if (!CssSyntax.IsIdentifier(className, allowCustomProperty: false))
        {
            throw new ArgumentException("A safe CSS class name is required.", nameof(className));
        }

        return new($"& > .{className}", false);
    }

    public static CssSelector DescendantClass(string className)
    {
        if (!CssSyntax.IsIdentifier(className, allowCustomProperty: false))
        {
            throw new ArgumentException("A safe CSS class name is required.", nameof(className));
        }

        return new($"& .{className}", false);
    }

    public static CssSelector Data(string name, string value)
    {
        if (!CssSyntax.IsIdentifier(name, allowCustomProperty: false) ||
            value.Length > 256 || value.Any(static c => char.IsControl(c) || c is '\'' or '"' or '\\'))
        {
            throw new ArgumentException("A safe data attribute selector is required.");
        }

        return new($"&[data-{name}='{value}']", false);
    }

    public static CssSelector RawUnsafe(string value) => new(value, true);
}

public readonly record struct MediaQuery
{
    private MediaQuery(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static MediaQuery MinWidth(CssLength width) => new($"(min-width:{width})");
    public static MediaQuery MaxWidth(CssLength width) => new($"(max-width:{width})");
    public static MediaQuery PrefersReducedMotion { get; } = new("(prefers-reduced-motion:reduce)");
    public static MediaQuery DarkColorScheme { get; } = new("(prefers-color-scheme:dark)");
}

public readonly record struct SupportsQuery
{
    private SupportsQuery(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static SupportsQuery Property(CssPropertyName property, CssValue value) =>
        new($"({property.Value}:{value.Text})");
}

public readonly record struct ContainerQuery
{
    private ContainerQuery(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static ContainerQuery MinWidth(CssLength width) => new($"(min-width:{width})");
    public static ContainerQuery MaxWidth(CssLength width) => new($"(max-width:{width})");
}
