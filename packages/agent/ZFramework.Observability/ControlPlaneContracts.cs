using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZFramework.Abstractions;

namespace ZFramework.Observability;

[JsonConverter(typeof(ControlPlaneIdJsonConverter))]
public readonly record struct ControlPlaneId
{
    public ControlPlaneId(string value)
    {
        Value = new ContributionId(value).Value;
    }

    public string Value { get; }
    public override string ToString() => Value;
}

public sealed class ControlPlaneIdJsonConverter : JsonConverter<ControlPlaneId>
{
    public override ControlPlaneId Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("Control-plane ID cannot be null."));

    public override void Write(
        Utf8JsonWriter writer,
        ControlPlaneId value,
        JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

public enum DataClassification
{
    Public,
    Internal,
    Confidential,
    Secret
}

public enum ActionRisk
{
    ReadOnly,
    Reversible,
    Stateful,
    Destructive,
    ArbitraryCodeExecution
}

public sealed record ObservationDescriptor(
    ControlPlaneId Id,
    string Title,
    string Version,
    DataClassification Classification,
    TimeSpan Timeout,
    int MaximumResponseBytes,
    string? RequiredScope = null,
    int MaximumRequestBytes = 64 * 1024);

public sealed record ActionDescriptor(
    ControlPlaneId Id,
    string Title,
    string Version,
    ActionRisk Risk,
    IReadOnlySet<string> RequiredScopes,
    bool RequiresApproval,
    bool SupportsDryRun,
    TimeSpan Timeout,
    string AuditCategory,
    int MaximumRequestBytes = 256 * 1024,
    int MaximumResponseBytes = 512 * 1024);

public sealed record InspectorDescriptor(
    ControlPlaneId Id,
    string Title,
    string Icon,
    string Version);

public sealed record CommandDescriptor(
    ControlPlaneId Id,
    string Title,
    string Version,
    ActionRisk Risk,
    IReadOnlySet<string> RequiredScopes);

public sealed record ObservationRegistration(
    ObservationDescriptor Descriptor,
    Func<JsonNode?, ObservationContext, ValueTask<JsonNode?>> Read);

public sealed record ActionRegistration(
    ActionDescriptor Descriptor,
    Func<JsonNode?, ActionContext, ValueTask<JsonNode?>> Execute);

public sealed record ObservationContext(
    string CorrelationId,
    PluginOwner? Owner,
    CancellationToken CancellationToken);

public sealed record ActionContext(
    string CorrelationId,
    PluginOwner? Owner,
    bool DryRun,
    CancellationToken CancellationToken);

public sealed record ControlPlaneCaller(
    string Subject,
    IReadOnlySet<string> Scopes,
    bool Approved);

public sealed record ObservationEnvelope(
    JsonNode? Data,
    long HostGeneration,
    IReadOnlyDictionary<string, long> PluginGenerations,
    long ClusterEpoch,
    DateTimeOffset CapturedAt,
    bool Truncated,
    string? NextCursor,
    RedactionSummary Redaction,
    string CorrelationId);

public sealed record RedactionSummary(int FieldsRemoved, DataClassification MaximumClassification);

public sealed record InspectorNode(
    string Id,
    string Label,
    string? Icon,
    IReadOnlyList<string> Tags,
    bool HasChildren,
    string? Source,
    PluginOwner? Owner);

public static class ControlPlaneCatalogs
{
    public static ContributionCatalogId Observations { get; } = new("z.agent.observations");
    public static ContributionCatalogId Actions { get; } = new("z.agent.actions");
    public static ContributionCatalogId Inspectors { get; } = new("z.agent.inspectors");
    public static ContributionCatalogId Commands { get; } = new("z.agent.commands");
}
