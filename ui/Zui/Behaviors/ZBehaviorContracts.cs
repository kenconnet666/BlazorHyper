using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Zui.Behaviors;

public readonly record struct ZBehavior<TOptions>
{
    public ZBehavior(string id)
    {
        ZBehaviorId.Validate(id);
        Id = id;
    }

    public string Id { get; }

    public ZBehaviorAttachment Attach(TOptions options, JsonSerializerOptions? json = null)
    {
        ZBehaviorId.Validate(Id);
        ArgumentNullException.ThrowIfNull(options);
        return new ZBehaviorAttachment(
            Id,
            JsonSerializer.SerializeToElement(options, json ?? ZBehaviorJson.Options));
    }

    public ZBehaviorAttachment Attach(TOptions options, JsonTypeInfo<TOptions> jsonTypeInfo)
    {
        ZBehaviorId.Validate(Id);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return new ZBehaviorAttachment(Id, JsonSerializer.SerializeToElement(options, jsonTypeInfo));
    }
}

public sealed record ZBehaviorAttachment(string Id, JsonElement Options);

public sealed record ZBehaviorDescriptor(
    string Id,
    string ModulePath,
    string ExportName,
    string Revision,
    string Owner);

public sealed record ZBehaviorNodeSnapshot(
    string NodeId,
    IReadOnlyList<ZBehaviorBrowserAttachment> Behaviors);

public sealed record ZBehaviorBrowserAttachment(
    string Id,
    string ModulePath,
    string ExportName,
    string Revision,
    JsonElement Options);

internal static partial class ZBehaviorId
{
    [GeneratedRegex("^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static void Validate(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 96 || !Pattern().IsMatch(id))
        {
            throw new ArgumentException(
                "A behavior ID must be a lower-case dotted or dashed identifier.",
                nameof(id));
        }
    }
}

internal static class ZBehaviorJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
