using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public sealed class PluginRouteTable
{
    private readonly RouteEntry[] _routes;

    private PluginRouteTable(RouteEntry[] routes)
    {
        _routes = routes;
    }

    public static PluginRouteTable Build(PluginRuntimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        PluginContribution<PluginPageRegistration>[] registrations = snapshot.Contributions
            .Get<PluginPageRegistration>(PluginPageContributions.Catalog)
            .ToArray();
        foreach (IGrouping<string, PluginContribution<PluginPageRegistration>> duplicate in registrations
                     .GroupBy(
                         static registration => registration.Value.Descriptor.Pattern.Signature,
                         StringComparer.Ordinal)
                     .Where(static group => group.Count() > 1))
        {
            throw new InvalidOperationException(
                $"Ambiguous plugin route shape '{duplicate.Key}': {string.Join(", ", duplicate.Select(static item => item.Value.Descriptor.Id))}.");
        }

        return new PluginRouteTable(
            registrations
                .Select(static registration => new RouteEntry(registration, registration.Value.Descriptor.Pattern))
                .OrderByDescending(static route => route.Pattern.Specificity)
                .ThenBy(static route => route.Registration.Value.Descriptor.Id.Value, StringComparer.Ordinal)
                .ToArray());
    }

    public PluginRouteMatch? Match(string path)
    {
        foreach (RouteEntry route in _routes)
        {
            if (route.Pattern.TryMatch(path, out IReadOnlyDictionary<string, string>? values))
            {
                return new PluginRouteMatch(route.Registration, values);
            }
        }

        return null;
    }

    private sealed record RouteEntry(
        PluginContribution<PluginPageRegistration> Registration,
        PluginRoutePattern Pattern);
}

public sealed record PluginRouteMatch(
    PluginContribution<PluginPageRegistration> Registration,
    IReadOnlyDictionary<string, string> Values);
