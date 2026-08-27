using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Server;
using ZFramework.Observability;

namespace ZFramework.Mcp;

[McpServerToolType]
public sealed class McpControlPlaneTools
{
    [McpServerTool(Name = "system_get_summary", ReadOnly = true, Idempotent = true)]
    [Description("Returns a generation-consistent BlazorHyper system and plugin summary.")]
    public static JsonObject GetSystemSummary(ControlPlaneCatalogService catalog) =>
        catalog.GetSystemSummary();

    [McpServerTool(Name = "observation_list", ReadOnly = true, Idempotent = true)]
    [Description("Lists system-owned and plugin-owned read-only observations in the active snapshot.")]
    public static IReadOnlyList<ControlPlaneCatalogEntry> ListObservations(
        ControlPlaneCatalogService catalog) => catalog.GetObservationCatalog();

    [McpServerTool(Name = "observation_read", ReadOnly = true)]
    [Description("Reads one system or plugin observation by stable ID using the active generation snapshot.")]
    public static ValueTask<ObservationEnvelope> ReadObservation(
        string id,
        JsonNode? request,
        ObservationService observations,
        McpControlPlaneOptions options,
        IHttpContextAccessor httpContextAccessor,
        CancellationToken cancellationToken) => observations.ReadAsync(
        new ControlPlaneId(id),
        request,
            CreateCaller(httpContextAccessor.HttpContext?.User, options),
        cancellationToken);

    [McpServerTool(Name = "action_list", ReadOnly = true, Idempotent = true)]
    [Description("Lists mutating and read-only actions with owner generation and risk classification.")]
    public static IReadOnlyList<ControlPlaneCatalogEntry> ListActions(
        ControlPlaneCatalogService catalog) => catalog.GetActionCatalog();

    [McpServerTool(Name = "action_invoke")]
    [Description("Invokes one registered action with scope, risk, approval, timeout, audit, and idempotency enforcement.")]
    public static ValueTask<ActionResult> InvokeAction(
        string id,
        JsonNode? request,
        bool dryRun,
        string? idempotencyKey,
        ActionService actions,
        McpControlPlaneOptions options,
        IHttpContextAccessor httpContextAccessor,
        CancellationToken cancellationToken) => actions.InvokeAsync(
        new ControlPlaneId(id),
        request,
            CreateCaller(httpContextAccessor.HttpContext?.User, options),
        new ActionInvocationOptions(dryRun, idempotencyKey),
        cancellationToken);

    [McpServerTool(Name = "timeline_query", ReadOnly = true, Idempotent = true)]
    [Description("Queries the shared structured runtime timeline after an optional sequence cursor.")]
    public static IReadOnlyList<TimelineEvent> QueryTimeline(
        long afterSequence,
        string? layer,
        string? correlationId,
        TimelineStore timeline,
        McpControlPlaneOptions options) => timeline.Query(
        afterSequence,
        options.TimelinePageSize,
        layer,
        correlationId);

    private static ControlPlaneCaller CreateCaller(
        ClaimsPrincipal? principal,
        McpControlPlaneOptions options)
    {
        if (principal?.Identity?.IsAuthenticated == true)
        {
            var scopes = principal.Claims
                .Where(static claim => claim.Type is "scope" or "scp")
                .SelectMany(static claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .ToHashSet(StringComparer.Ordinal);
            return new ControlPlaneCaller(
                principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.Identity.Name ?? "authenticated",
                scopes,
                Approved: false);
        }

        return new ControlPlaneCaller(
            "trusted-local",
            options.TrustedLocalScopes,
            options.TrustedLocalApproval);
    }
}
