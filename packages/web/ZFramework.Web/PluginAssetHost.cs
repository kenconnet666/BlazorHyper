using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public sealed record PluginAssetRegistration(
    string AssetId,
    string ContentType,
    ContentHash Revision,
    Func<CancellationToken, ValueTask<Stream>> OpenRead,
    IReadOnlyList<string> Dependencies,
    bool Immediate);

public static class PluginAssetContributions
{
    public static ContributionCatalogId Catalog { get; } = new("z.web.assets");

    public static EffectRegistration AddAsset(
        this IPluginContext context,
        PluginAssetRegistration asset)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(asset);
        ValidateAssetId(asset.AssetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(asset.ContentType);
        ArgumentNullException.ThrowIfNull(asset.OpenRead);
        return context.Contributions.Add(
            Catalog,
            new ContributionId(asset.AssetId.Replace('/', '.')),
            asset);
    }

    internal static void ValidateAssetId(string assetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        string normalized = assetId.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Length > 512 ||
            normalized.Split('/').Any(static segment =>
                segment.Length == 0 || segment is "." or ".." ||
                segment.Any(static character => char.IsControl(character))))
        {
            throw new ArgumentException("Asset ID must be a safe relative path.", nameof(assetId));
        }
    }
}

public static class PluginAssetEndpointExtensions
{
    public static IEndpointConventionBuilder MapPluginAssets(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapGet(
            "/plugins/{entryId}/{generation:long}/assets/{**assetId}",
            async context =>
            {
                PluginGenerationManager generations =
                    context.RequestServices.GetRequiredService<PluginGenerationManager>();
                PluginRuntimeSnapshot snapshot = generations.Current;
                var entryId = new PluginEntryId(
                    context.Request.RouteValues["entryId"]?.ToString() ?? string.Empty);
                long generationValue = Convert.ToInt64(
                    context.Request.RouteValues["generation"],
                    System.Globalization.CultureInfo.InvariantCulture);
                string assetId = context.Request.RouteValues["assetId"]?.ToString() ?? string.Empty;
                PluginAssetContributions.ValidateAssetId(assetId);

                PluginContribution<PluginAssetRegistration>? contribution = snapshot.Contributions
                    .Get<PluginAssetRegistration>(PluginAssetContributions.Catalog)
                    .SingleOrDefault(candidate =>
                        candidate.Owner.EntryId == entryId &&
                        candidate.Owner.Generation.Value == generationValue &&
                        string.Equals(candidate.Value.AssetId, assetId, StringComparison.Ordinal));
                if (contribution is null ||
                    !snapshot.Fibers.TryGetValue(entryId, out PluginFiber? fiber) ||
                    fiber.Owner.Generation != contribution.Owner.Generation ||
                    fiber.State != PluginFiberState.Active)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                string etag = $"\"{contribution.Value.Revision.Value}\"";
                if (context.Request.GetTypedHeaders().IfNoneMatch.Any(tag =>
                        string.Equals(tag.Tag.Value, etag, StringComparison.Ordinal)))
                {
                    context.Response.StatusCode = StatusCodes.Status304NotModified;
                    return;
                }

                await using PluginGenerationLease lease = fiber.Leases.Acquire(
                    PluginLeaseKind.Stream,
                    context.TraceIdentifier,
                    assetId);
                await using Stream stream = await contribution.Value.OpenRead(context.RequestAborted);
                context.Response.ContentType = contribution.Value.ContentType;
                context.Response.GetTypedHeaders().ETag = new EntityTagHeaderValue(etag);
                context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
                await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
            });
    }
}
