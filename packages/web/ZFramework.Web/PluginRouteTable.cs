using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web;

public sealed class PluginRouteTable
{
    private readonly IReadOnlyDictionary<string, RouteEntry> _literalRoutes;
    private readonly RouteEntry[] _parameterizedRoutes;

    private PluginRouteTable(
        IReadOnlyDictionary<string, RouteEntry> literalRoutes,
        RouteEntry[] parameterizedRoutes)
    {
        _literalRoutes = literalRoutes;
        _parameterizedRoutes = parameterizedRoutes;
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

        RouteEntry[] routes = registrations
            .Select(static registration => new RouteEntry(registration, registration.Value.Descriptor.Pattern))
            .ToArray();
        return new PluginRouteTable(
            routes
                .Where(static route => route.Pattern.LiteralLookupKey is not null)
                .ToDictionary(
                    static route => route.Pattern.LiteralLookupKey!,
                    StringComparer.OrdinalIgnoreCase),
            routes
                .Where(static route => route.Pattern.LiteralLookupKey is null)
                .OrderByDescending(static route => route.Pattern.Specificity)
                .ThenBy(static route => route.Registration.Value.Descriptor.Id.Value, StringComparer.Ordinal)
                .ToArray());
    }

    public PluginRouteMatch? Match(string path)
    {
        if (_literalRoutes.TryGetValue(
                PluginRoutePattern.CreateLiteralLookupKey(path),
                out RouteEntry? literal))
        {
            return new PluginRouteMatch(
                literal.Registration,
                System.Collections.Immutable.ImmutableDictionary<string, string>.Empty);
        }

        foreach (RouteEntry route in _parameterizedRoutes)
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
