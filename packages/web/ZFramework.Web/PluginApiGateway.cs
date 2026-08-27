using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public sealed record PluginApiRegistration(
    string Method,
    PluginRoutePattern Pattern,
    Func<PluginApiContext, ValueTask<IResult>> Handler)
{
    public IReadOnlySet<PermissionId> RequiredPermissions { get; init; } = new HashSet<PermissionId>();
}

public sealed record PluginApiContext(
    HttpContext HttpContext,
    PluginOwner Owner,
    IReadOnlyDictionary<string, string> RouteValues,
    long SnapshotRevision,
    CancellationToken CancellationToken);

public static class PluginApiContributions
{
    public static ContributionCatalogId Catalog { get; } = new("z.web.api");

    public static EffectRegistration AddApi(
        this IPluginContext context,
        ContributionId id,
        string method,
        PluginRoutePattern pattern,
        Func<PluginApiContext, ValueTask<IResult>> handler,
        IReadOnlySet<PermissionId>? requiredPermissions = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(handler);
        return context.Contributions.Add(
            Catalog,
            id,
            new PluginApiRegistration(method.ToUpperInvariant(), pattern, handler)
            {
                RequiredPermissions = requiredPermissions ?? new HashSet<PermissionId>()
            });
    }

    public static EffectRegistration AddJsonAction<TCommand, TResult>(
        this IPluginContext context,
        ContributionId id,
        PluginRoutePattern pattern,
        PageAction<TCommand, TResult> action,
        JsonTypeInfo<TCommand> commandTypeInfo,
        JsonTypeInfo<PageActionResult<TResult>> resultTypeInfo,
        IReadOnlySet<PermissionId>? requiredPermissions = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(commandTypeInfo);
        ArgumentNullException.ThrowIfNull(resultTypeInfo);
        return context.AddApi(
            id,
            "POST",
            pattern,
            async api =>
            {
                TCommand? command;
                try
                {
                    command = await api.HttpContext.Request.ReadFromJsonAsync(
                        commandTypeInfo,
                        api.CancellationToken);
                }
                catch (JsonException)
                {
                    return Results.BadRequest(new { code = "invalid_json" });
                }
                if (command is null) return Results.BadRequest(new { code = "missing_command" });

                var page = new PageContext(
                    api.Owner,
                    new PluginRouteId(id.Value),
                    api.RouteValues,
                    api.SnapshotRevision,
                    api.CancellationToken);
                PageActionResult<TResult> result = await action.ExecuteAsync(
                    command,
                    new PageActionContext(
                        page,
                        api.HttpContext.TraceIdentifier,
                        api.HttpContext.Request.Headers["Idempotency-Key"].FirstOrDefault(),
                        api.CancellationToken));
                if (result.Status == PageActionStatus.Redirect)
                {
                    return Results.Redirect(result.RedirectLocation!, permanent: false, preserveMethod: false);
                }
                int status = result.Status switch
                {
                    PageActionStatus.Succeeded => StatusCodes.Status200OK,
                    PageActionStatus.ValidationFailed => StatusCodes.Status400BadRequest,
                    PageActionStatus.Conflict => StatusCodes.Status409Conflict,
                    _ => StatusCodes.Status500InternalServerError
                };
                return Results.Json(result, resultTypeInfo, statusCode: status);
            },
            requiredPermissions);
    }
}

public static class PluginApiGatewayEndpointExtensions
{
    public static IEndpointConventionBuilder MapPluginApiGateway(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.Map(
            "/api/plugins/{entryId}/{**route}",
            async context =>
            {
                PluginGenerationManager generations =
                    context.RequestServices.GetRequiredService<PluginGenerationManager>();
                PluginRuntimeSnapshot snapshot = generations.Current;
                var entryId = new PluginEntryId(
                    context.Request.RouteValues["entryId"]?.ToString() ?? string.Empty);
                string path = "/" + (context.Request.RouteValues["route"]?.ToString() ?? string.Empty);
                string method = context.Request.Method.ToUpperInvariant();
                PluginContribution<PluginApiRegistration>[] matches = snapshot.Contributions
                    .Get<PluginApiRegistration>(PluginApiContributions.Catalog)
                    .Where(registration =>
                        registration.Owner.EntryId == entryId &&
                        string.Equals(registration.Value.Method, method, StringComparison.Ordinal) &&
                        registration.Value.Pattern.TryMatch(path, out _))
                    .OrderByDescending(static registration => registration.Value.Pattern.Specificity)
                    .ToArray();
                if (matches.Length == 0)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                PluginContribution<PluginApiRegistration> selected = matches[0];
                if (!selected.Value.Pattern.TryMatch(path, out IReadOnlyDictionary<string, string>? values) ||
                    !snapshot.Fibers.TryGetValue(entryId, out PluginFiber? fiber) ||
                    fiber.Owner.Generation != selected.Owner.Generation ||
                    fiber.State != PluginFiberState.Active)
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    return;
                }

                IPluginAuthorizationService authorization =
                    context.RequestServices.GetRequiredService<IPluginAuthorizationService>();
                if (!await authorization.AuthorizeAsync(
                        context.User,
                        selected.Value.RequiredPermissions,
                        context.RequestAborted))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                await using PluginGenerationLease lease = fiber.Leases.Acquire(
                    PluginLeaseKind.ApiRequest,
                    context.TraceIdentifier,
                    path);
                IResult result = await selected.Value.Handler(
                    new PluginApiContext(
                        context,
                        selected.Owner,
                        values,
                        snapshot.Revision,
                        context.RequestAborted));
                await result.ExecuteAsync(context);
            });
    }
}
