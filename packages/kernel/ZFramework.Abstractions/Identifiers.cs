using System.Text.RegularExpressions;

namespace ZFramework.Abstractions;

public readonly record struct PluginId
{
    public PluginId(string value)
    {
        Value = StableId.Validate(value, nameof(value));
    }

    public string Value { get; }
    public override string ToString() => Value;
}

public readonly record struct PluginEntryId
{
    public PluginEntryId(string value)
    {
        Value = StableId.Validate(value, nameof(value));
    }

    public string Value { get; }
    public override string ToString() => Value;
}

public readonly record struct PluginGeneration
{
    public PluginGeneration(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        Value = value;
    }

    public long Value { get; }
    public static PluginGeneration Initial { get; } = new(0);
    public PluginGeneration Next() => new(checked(Value + 1));
    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public readonly record struct FiberId(Guid Value)
{
    public static FiberId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("n");
}

public readonly record struct EffectId(Guid Value)
{
    public static EffectId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("n");
}

public readonly record struct LeaseId(Guid Value)
{
    public static LeaseId New() => new(Guid.NewGuid());
    public override string ToString() => Value.ToString("n");
}

public readonly record struct ContentHash
{
    private static readonly Regex Sha256Pattern = new(
        "^[0-9a-f]{64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public ContentHash(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.ToLowerInvariant();
        if (!Sha256Pattern.IsMatch(normalized))
        {
            throw new ArgumentException("A lowercase SHA-256 hash is required.", nameof(value));
        }

        Value = normalized;
    }

    public string Value { get; }
    public override string ToString() => Value;
}

public sealed record PluginOwner(
    PluginEntryId EntryId,
    PluginGeneration Generation,
    FiberId FiberId)
{
    public override string ToString() => $"{EntryId}@{Generation}/{FiberId}";
}

internal static partial class StableId
{
    [GeneratedRegex(
        "^[a-z][a-z0-9]*(?:[._-][a-z0-9]+)*$",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();

    public static string Validate(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > 160 || !Pattern().IsMatch(value))
        {
            throw new ArgumentException(
                "Stable IDs must be lowercase dot/dash/underscore separated identifiers.",
                parameterName);
        }

        return value;
    }
}
