using System.Text.Json.Nodes;
using ZFramework.Plugins;

namespace ZFramework.Observability;

public sealed class ControlPlaneCatalogService(
    PluginGenerationManager generations,
    SystemControlPlaneRegistry system)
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

    private IReadOnlyList<ControlPlaneCatalogEntry> GetObservationCatalog(
        PluginRuntimeSnapshot snapshot) => MergeUnique(
        snapshot.Contributions
            .Get<ObservationRegistration>(ControlPlaneCatalogs.Observations)
            .Select(static item => new ControlPlaneCatalogEntry(
                item.Value.Descriptor.Id,
                item.Value.Descriptor.Title,
                item.Value.Descriptor.Version,
                item.Owner,
                ActionRisk.ReadOnly)),
        system.Observations().Select(static item => new ControlPlaneCatalogEntry(
            item.Descriptor.Id,
            item.Descriptor.Title,
            item.Descriptor.Version,
            null,
            ActionRisk.ReadOnly)));

    private IReadOnlyList<ControlPlaneCatalogEntry> GetActionCatalog(
        PluginRuntimeSnapshot snapshot) => MergeUnique(
        snapshot.Contributions
            .Get<ActionRegistration>(ControlPlaneCatalogs.Actions)
            .Select(static item => new ControlPlaneCatalogEntry(
                item.Value.Descriptor.Id,
                item.Value.Descriptor.Title,
                item.Value.Descriptor.Version,
                item.Owner,
                item.Value.Descriptor.Risk)),
        system.Actions().Select(static item => new ControlPlaneCatalogEntry(
            item.Descriptor.Id,
            item.Descriptor.Title,
            item.Descriptor.Version,
            null,
            item.Descriptor.Risk)));

    private static IReadOnlyList<ControlPlaneCatalogEntry> MergeUnique(
        IEnumerable<ControlPlaneCatalogEntry> plugin,
        IEnumerable<ControlPlaneCatalogEntry> system)
    {
        ControlPlaneCatalogEntry[] entries = plugin.Concat(system)
            .OrderBy(static entry => entry.Id.Value, StringComparer.Ordinal)
            .ToArray();
        IGrouping<ControlPlaneId, ControlPlaneCatalogEntry>? duplicate = entries
            .GroupBy(static entry => entry.Id)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException(
                $"Control-plane ID '{duplicate.Key}' is registered more than once.");
        }
        return entries;
    }
}

public sealed record ControlPlaneCatalogEntry(
    ControlPlaneId Id,
    string Title,
    string Version,
    ZFramework.Abstractions.PluginOwner? Owner,
    ActionRisk Risk);
