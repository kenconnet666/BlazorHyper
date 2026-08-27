using System.Collections.Immutable;

namespace ZFramework.Web;

public sealed class PluginRoutePattern
{
    private readonly ImmutableArray<Segment> _segments;

    public PluginRoutePattern(string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        string normalized = NormalizePath(pattern);
        _segments = Parse(normalized);
        Pattern = normalized;
        Signature = string.Join('/', _segments.Select(static segment => segment.Signature));
        Specificity = _segments.Count(static segment => segment.Kind == SegmentKind.Literal) * 100 +
                      _segments.Length;
    }

    public string Pattern { get; }
    public string Signature { get; }
    public int Specificity { get; }

    internal string? LiteralLookupKey => _segments.All(static segment => segment.Kind == SegmentKind.Literal)
        ? JoinLookupSegments(_segments.Select(static segment => segment.Value))
        : null;

    internal static string CreateLiteralLookupKey(string path) =>
        JoinLookupSegments(Split(NormalizePath(path)).Select(Uri.UnescapeDataString));

    public bool TryMatch(string path, out IReadOnlyDictionary<string, string> values)
    {
        string[] actual = Split(NormalizePath(path));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        int actualIndex = 0;
        foreach (Segment segment in _segments)
        {
            if (segment.Kind == SegmentKind.CatchAll)
            {
                result.Add(
                    segment.Value,
                    Uri.UnescapeDataString(string.Join('/', actual.Skip(actualIndex))));
                actualIndex = actual.Length;
                break;
            }

            if (actualIndex >= actual.Length)
            {
                values = ImmutableDictionary<string, string>.Empty;
                return false;
            }

            string value = Uri.UnescapeDataString(actual[actualIndex++]);
            if (segment.Kind == SegmentKind.Literal)
            {
                if (!string.Equals(segment.Value, value, StringComparison.OrdinalIgnoreCase))
                {
                    values = ImmutableDictionary<string, string>.Empty;
                    return false;
                }
            }
            else
            {
                result.Add(segment.Value, value);
            }
        }

        values = result;
        return actualIndex == actual.Length;
    }

    public string Build(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var segments = new List<string>(_segments.Length);
        foreach (Segment segment in _segments)
        {
            if (segment.Kind == SegmentKind.Literal)
            {
                segments.Add(segment.Value);
                continue;
            }

            if (!values.TryGetValue(segment.Value, out object? raw) || raw is null)
            {
                throw new ArgumentException($"Route value '{segment.Value}' is required.", nameof(values));
            }

            string value = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            segments.Add(
                segment.Kind == SegmentKind.CatchAll
                    ? string.Join('/', value.Split('/').Select(Uri.EscapeDataString))
                    : Uri.EscapeDataString(value));
        }

        return "/" + string.Join('/', segments);
    }

    private static ImmutableArray<Segment> Parse(string normalized)
    {
        string[] parts = Split(normalized);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var segments = ImmutableArray.CreateBuilder<Segment>(parts.Length);
        for (int index = 0; index < parts.Length; index++)
        {
            string part = parts[index];
            if (part.StartsWith('{') && part.EndsWith('}'))
            {
                string name = part[1..^1];
                SegmentKind kind = name.StartsWith('*') ? SegmentKind.CatchAll : SegmentKind.Parameter;
                if (kind == SegmentKind.CatchAll)
                {
                    name = name[1..];
                    if (index != parts.Length - 1)
                    {
                        throw new ArgumentException("A catch-all route parameter must be last.", nameof(normalized));
                    }
                }

                if (!IsParameterName(name) || !names.Add(name))
                {
                    throw new ArgumentException($"Invalid or duplicate route parameter '{name}'.", nameof(normalized));
                }

                segments.Add(new Segment(kind, name));
            }
            else
            {
                if (part.IndexOfAny(['{', '}']) >= 0 || part is "." or "..")
                {
                    throw new ArgumentException($"Invalid route segment '{part}'.", nameof(normalized));
                }

                segments.Add(new Segment(SegmentKind.Literal, Uri.UnescapeDataString(part)));
            }
        }

        return segments.MoveToImmutable();
    }

    private static string NormalizePath(string path)
    {
        string value = path.Split(['?', '#'], 2)[0].Replace('\\', '/').Trim();
        value = "/" + value.Trim('/');
        if (value.Length > 2_048 || value.Contains("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("Route path is invalid.", nameof(path));
        }

        return value;
    }

    private static string[] Split(string path) =>
        path == "/" ? [] : path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static string JoinLookupSegments(IEnumerable<string> segments) =>
        string.Join('\u001f', segments);

    private static bool IsParameterName(string value) =>
        value.Length is > 0 and <= 80 &&
        (char.IsLetter(value[0]) || value[0] == '_') &&
        value.All(static character => char.IsLetterOrDigit(character) || character is '_' or '-');

    private enum SegmentKind { Literal, Parameter, CatchAll }

    private sealed record Segment(SegmentKind Kind, string Value)
    {
        public string Signature => Kind switch
        {
            SegmentKind.Literal => "l:" + Value.ToLowerInvariant(),
            SegmentKind.Parameter => "p",
            SegmentKind.CatchAll => "c",
            _ => throw new ArgumentOutOfRangeException()
        };
    }
}
