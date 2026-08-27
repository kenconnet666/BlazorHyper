using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace ZFramework.Abstractions;

public readonly record struct SemanticVersion : IComparable<SemanticVersion>
{
    private static readonly Regex SemVerPattern = new(
        "^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\\.[0-9A-Za-z-]+)*))?(?:\\+([0-9A-Za-z-]+(?:\\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    public SemanticVersion(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!SemVerPattern.IsMatch(value) || !NuGetVersion.TryParse(value, out NuGetVersion? parsed))
        {
            throw new ArgumentException("A strict Semantic Version 2.0 value is required.", nameof(value));
        }

        Value = parsed.ToNormalizedString();
    }

    public string Value { get; }

    public int CompareTo(SemanticVersion other) => Parse().CompareTo(other.Parse());

    internal NuGetVersion Parse() => NuGetVersion.Parse(Value);

    public override string ToString() => Value;
}

public readonly record struct SemanticVersionRange
{
    public SemanticVersionRange(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!VersionRange.TryParse(value, out VersionRange? parsed))
        {
            throw new ArgumentException("A valid NuGet semantic version range is required.", nameof(value));
        }

        Value = parsed.ToNormalizedString();
    }

    public string Value { get; }

    public bool Satisfies(SemanticVersion version) => Parse().Satisfies(version.Parse());

    internal VersionRange Parse() => VersionRange.Parse(Value);

    public override string ToString() => Value;
}
