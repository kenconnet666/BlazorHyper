using System.Security.Claims;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public readonly record struct PermissionId
{
    public PermissionId(string value) => Value = new ContributionId(value).Value;
    public string Value { get; }
    public override string ToString() => Value;
}

public sealed record PermissionDescriptor(PermissionId Id, string DisplayName, string? Description = null);

public sealed record PluginNavigationItem(
    ContributionId Id,
    string Label,
    string Path,
    int Order,
    IReadOnlySet<PermissionId> RequiredPermissions);

public interface IPluginAuthorizationService
{
    ValueTask<bool> AuthorizeAsync(
        ClaimsPrincipal principal,
        IReadOnlySet<PermissionId> requiredPermissions,
        CancellationToken cancellationToken = default);
}

public sealed class ClaimsPluginAuthorizationService : IPluginAuthorizationService
{
    public ValueTask<bool> AuthorizeAsync(
        ClaimsPrincipal principal,
        IReadOnlySet<PermissionId> requiredPermissions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(requiredPermissions);
        cancellationToken.ThrowIfCancellationRequested();
        if (requiredPermissions.Count == 0) return ValueTask.FromResult(true);
        if (principal.IsInRole("admin")) return ValueTask.FromResult(true);
        HashSet<string> granted = principal.Claims
            .Where(static claim => claim.Type == "permission")
            .Select(static claim => claim.Value)
            .ToHashSet(StringComparer.Ordinal);
        return ValueTask.FromResult(requiredPermissions.All(permission => granted.Contains(permission.Value)));
    }
}

public static class PluginShellContributions
{
    public static ContributionCatalogId Permissions { get; } = new("z.web.permissions");
    public static ContributionCatalogId Navigation { get; } = new("z.web.navigation");

    public static EffectRegistration AddPermission(
        this IPluginContext context,
        PermissionDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(descriptor);
        return context.Contributions.Add(
            Permissions,
            new ContributionId(descriptor.Id.Value),
            descriptor);
    }

    public static EffectRegistration AddNavigation(
        this IPluginContext context,
        PluginNavigationItem item)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(item);
        if (!item.Path.StartsWith('/', StringComparison.Ordinal) || item.Path.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("Navigation paths must be local absolute paths.", nameof(item));
        }
        return context.Contributions.Add(Navigation, item.Id, item);
    }

    public static async ValueTask<IReadOnlyList<PluginContribution<PluginNavigationItem>>> VisibleNavigationAsync(
        PluginRuntimeSnapshot snapshot,
        ClaimsPrincipal principal,
        IPluginAuthorizationService authorization,
        CancellationToken cancellationToken = default)
    {
        var visible = new List<PluginContribution<PluginNavigationItem>>();
        foreach (PluginContribution<PluginNavigationItem> item in snapshot.Contributions
                     .Get<PluginNavigationItem>(Navigation)
                     .OrderBy(static item => item.Value.Order)
                     .ThenBy(static item => item.Value.Label, StringComparer.Ordinal))
        {
            if (await authorization.AuthorizeAsync(
                    principal,
                    item.Value.RequiredPermissions,
                    cancellationToken).ConfigureAwait(false))
            {
                visible.Add(item);
            }
        }
        return visible;
    }
}
