namespace Zui.Dom;

public enum DomNamespace
{
    Html,
    Svg
}

public readonly record struct DomTag
{
    private DomTag(string name, DomNamespace @namespace)
    {
        if (!IsName(name))
        {
            throw new ArgumentException($"Invalid DOM tag name '{name}'.", nameof(name));
        }

        Name = name;
        Namespace = @namespace;
    }

    public string Name { get; }
    public DomNamespace Namespace { get; }

    internal static DomTag Html(string name) => new(name, DomNamespace.Html);
    internal static DomTag Svg(string name) => new(name, DomNamespace.Svg);

    private static bool IsName(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        value.All(static character => char.IsLetterOrDigit(character) || character is '-' or '_');
}

public readonly record struct DomAttributeName
{
    private DomAttributeName(string value, bool isUnsafe)
    {
        if (!IsName(value))
        {
            throw new ArgumentException($"Invalid DOM attribute name '{value}'.", nameof(value));
        }

        Value = value;
        IsUnsafe = isUnsafe;
    }

    public string Value { get; }
    public bool IsUnsafe { get; }

    internal static DomAttributeName Known(string value) => new(value, false);
    public static DomAttributeName Unsafe(string value) => new(value, true);

    public static DomAttributeName Data(string name)
    {
        if (!IsSimpleName(name))
        {
            throw new ArgumentException("A safe data attribute suffix is required.", nameof(name));
        }

        return Known($"data-{name}");
    }

    private static bool IsName(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 256 &&
        value.All(static character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' or ':' or '.');

    private static bool IsSimpleName(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        value.All(static character => char.IsLower(character) || char.IsDigit(character) || character is '-' or '_');
}

public enum HtmlButtonType
{
    Button,
    Submit,
    Reset
}

public enum HtmlInputType
{
    Text,
    Search,
    Email,
    Password,
    Number,
    Checkbox,
    Radio,
    Date,
    Time,
    File,
    Hidden,
    Submit,
    Button
}

public enum AriaLive
{
    Off,
    Polite,
    Assertive
}
