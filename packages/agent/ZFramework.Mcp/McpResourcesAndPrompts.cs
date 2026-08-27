using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ZFramework.Observability;

namespace ZFramework.Mcp;

[McpServerResourceType]
public sealed class McpControlPlaneResources
{
    [McpServerResource(
        UriTemplate = "blazorhyper://system/summary",
        Name = "BlazorHyper system summary",
        MimeType = "application/json")]
    [Description("Generation-consistent plugin, capability, observation, and action summary.")]
    public static string SystemSummary(ControlPlaneCatalogService catalog) =>
        catalog.GetSystemSummary().ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    [McpServerResource(
        UriTemplate = "blazorhyper://timeline",
        Name = "BlazorHyper runtime timeline",
        MimeType = "application/json")]
    [Description("Most recent structured runtime events across plugins, actions, and observations.")]
    public static string Timeline(TimelineStore timeline, McpControlPlaneOptions options) =>
        JsonSerializer.Serialize(
            timeline.Query(limit: options.TimelinePageSize),
            new JsonSerializerOptions { WriteIndented = true });
}

[McpServerPromptType]
public sealed class McpDiagnosticPrompts
{
    [McpServerPrompt(Name = "diagnose-plugin-pending")]
    [Description("Guides diagnosis of a Pending plugin without mutating the runtime.")]
    public static string DiagnosePluginPending(string entryId) =>
        $"Inspect the active system summary, plugin dependency/capability evidence, and timeline for entry '{entryId}'. Explain the exact missing or cyclic dependency path. Do not reload or modify state unless the user explicitly approves a registered action.";

    [McpServerPrompt(Name = "diagnose-reload-leak")]
    [Description("Guides diagnosis of a collectible plugin generation that failed unload audit.")]
    public static string DiagnoseReloadLeak(string entryId) =>
        $"Inspect effects, leases, object handles, timeline, and unload evidence for '{entryId}'. Identify the stable-root-to-old-generation reference path and propose the smallest owned cleanup fix.";
}
