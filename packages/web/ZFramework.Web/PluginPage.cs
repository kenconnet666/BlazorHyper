using ZFramework.Abstractions;
using Zui.Blazor;
using Zui.Reactivity;

namespace ZFramework.Web;

public abstract class PluginPage : IAsyncDisposable
{
    public virtual ReactiveObject? State => null;

    public virtual ValueTask SetupAsync(PageContext context) => ValueTask.CompletedTask;

    public abstract void Compose(Ui ui);

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed record PageContext(
    PluginOwner Owner,
    PluginRouteId RouteId,
    IReadOnlyDictionary<string, string> RouteValues,
    long SnapshotRevision,
    CancellationToken CancellationToken);

public readonly record struct PluginRouteId
{
    public PluginRouteId(string value)
    {
        Value = new ContributionId(value).Value;
    }

    public string Value { get; }
    public override string ToString() => Value;
}

public sealed record PluginPageDescriptor(
    PluginRouteId Id,
    PluginRoutePattern Pattern,
    string Title)
{
    public IReadOnlySet<PermissionId> RequiredPermissions { get; init; } = new HashSet<PermissionId>();
}

public sealed record PluginPageRegistration(
    PluginPageDescriptor Descriptor,
    Func<PluginPage> CreatePage);

public static class PluginPageContributions
{
    public static ContributionCatalogId Catalog { get; } = new("z.web.pages");

    public static EffectRegistration AddPage(
        this IPluginContext context,
        PluginPageDescriptor descriptor,
        Func<PluginPage> createPage)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(createPage);
        return context.Contributions.Add(
            Catalog,
            new ContributionId(descriptor.Id.Value),
            new PluginPageRegistration(descriptor, createPage));
    }
}
