using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public sealed record PluginApiRegistration(
    string Method,
    PluginRoutePattern Pattern,
    Func<PluginApiContext, ValueTask<IResult>> Handler);

public sealed record PluginApiContext(
    HttpContext HttpContext,
    PluginOwner Owner,
    IReadOnlyDictionary<string, string> RouteValues,
    CancellationToken CancellationToken);

public static class PluginApiContributions
{
    public static ContributionCatalogId Catalog { get; } = new("z.web.api");

    public static EffectRegistration AddApi(
        this IPluginContext context,
        ContributionId id,
        string method,
        PluginRoutePattern pattern,
        Func<PluginApiContext, ValueTask<IResult>> handler)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(handler);
        return context.Contributions.Add(
            Catalog,
            id,
            new PluginApiRegistration(method.ToUpperInvariant(), pattern, handler));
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

                await using PluginGenerationLease lease = fiber.Leases.Acquire(
                    PluginLeaseKind.ApiRequest,
                    context.TraceIdentifier,
                    path);
                IResult result = await selected.Value.Handler(
                    new PluginApiContext(
                        context,
                        selected.Owner,
                        values,
                        context.RequestAborted));
                await result.ExecuteAsync(context);
            });
    }
}
