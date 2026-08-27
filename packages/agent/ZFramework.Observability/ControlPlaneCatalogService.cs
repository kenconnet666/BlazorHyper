using System.Text.Json.Nodes;
using ZFramework.Plugins;

namespace ZFramework.Observability;

public sealed class ControlPlaneCatalogService(PluginGenerationManager generations)
{
    public JsonObject GetSystemSummary()
    {
        PluginRuntimeSnapshot snapshot = generations.Current;
        return new JsonObject
        {
            ["revision"] = snapshot.Revision,
            ["capturedAt"] = snapshot.CapturedAt,
            ["plugins"] = new JsonArray(snapshot.Fibers.Values
                .OrderBy(static fiber => fiber.Entry.EntryId.Value, StringComparer.Ordinal)
                .Select(fiber => (JsonNode)new JsonObject
                {
                    ["entryId"] = fiber.Entry.EntryId.Value,
                    ["pluginId"] = fiber.Entry.Manifest.Id.Value,
                    ["version"] = fiber.Entry.Manifest.Version.Value,
                    ["generation"] = fiber.Owner.Generation.Value,
                    ["state"] = fiber.State.ToString(),
                    ["effects"] = fiber.Effects.Snapshot().Effects.Count,
                    ["leases"] = fiber.Leases.Snapshot().Active.Count
                }).ToArray()),
            ["capabilities"] = snapshot.Capabilities.Ids.Count,
            ["observations"] = GetObservationCatalog(snapshot).Count,
            ["actions"] = GetActionCatalog(snapshot).Count,
            ["inspectors"] = snapshot.Contributions
                .Get<InspectorDescriptor>(ControlPlaneCatalogs.Inspectors).Count,
            ["commands"] = snapshot.Contributions
                .Get<CommandDescriptor>(ControlPlaneCatalogs.Commands).Count
        };
    }

    public IReadOnlyList<ControlPlaneCatalogEntry> GetObservationCatalog() =>
        GetObservationCatalog(generations.Current);

    public IReadOnlyList<ControlPlaneCatalogEntry> GetActionCatalog() =>
        GetActionCatalog(generations.Current);

    private static IReadOnlyList<ControlPlaneCatalogEntry> GetObservationCatalog(
        PluginRuntimeSnapshot snapshot) => snapshot.Contributions
        .Get<ObservationRegistration>(ControlPlaneCatalogs.Observations)
        .Select(static item => new ControlPlaneCatalogEntry(
            item.Value.Descriptor.Id,
            item.Value.Descriptor.Title,
            item.Value.Descriptor.Version,
            item.Owner,
            ActionRisk.ReadOnly))
        .ToArray();

    private static IReadOnlyList<ControlPlaneCatalogEntry> GetActionCatalog(
        PluginRuntimeSnapshot snapshot) => snapshot.Contributions
        .Get<ActionRegistration>(ControlPlaneCatalogs.Actions)
        .Select(static item => new ControlPlaneCatalogEntry(
            item.Value.Descriptor.Id,
            item.Value.Descriptor.Title,
            item.Value.Descriptor.Version,
            item.Owner,
            item.Value.Descriptor.Risk))
        .ToArray();
}

public sealed record ControlPlaneCatalogEntry(
    ControlPlaneId Id,
    string Title,
    string Version,
    ZFramework.Abstractions.PluginOwner Owner,
    ActionRisk Risk);
