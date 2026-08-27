using System.Collections.Immutable;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed class PluginDependencyGraph
{
    private readonly ImmutableDictionary<PluginEntryId, PluginGraphNode> _nodes;
    private readonly ImmutableArray<PluginGraphEdge> _edges;
    private readonly ImmutableArray<PluginEntryId> _activationOrder;
    private readonly ImmutableDictionary<PluginEntryId, ImmutableArray<PluginPendingReason>> _pending;

    private PluginDependencyGraph(
        ImmutableDictionary<PluginEntryId, PluginGraphNode> nodes,
        ImmutableArray<PluginGraphEdge> edges,
        ImmutableArray<PluginEntryId> activationOrder,
        ImmutableDictionary<PluginEntryId, ImmutableArray<PluginPendingReason>> pending,
        IReadOnlyList<PluginDiagnostic> diagnostics)
    {
        _nodes = nodes;
        _edges = edges;
        _activationOrder = activationOrder;
        _pending = pending;
        Diagnostics = diagnostics;
    }

    public IReadOnlyDictionary<PluginEntryId, PluginGraphNode> Nodes => _nodes;
    public IReadOnlyList<PluginGraphEdge> Edges => _edges;
    public IReadOnlyList<PluginEntryId> ActivationOrder => _activationOrder;
    public IReadOnlyDictionary<PluginEntryId, ImmutableArray<PluginPendingReason>> Pending => _pending;
    public IReadOnlyList<PluginDiagnostic> Diagnostics { get; }

    public IReadOnlyList<PluginEntryId> RetirementOrder => _activationOrder.Reverse().ToArray();

    public static PluginDependencyGraph Resolve(
        IReadOnlyList<PluginProfileEntry> profile,
        SemanticVersion hostApi,
        bool development)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var diagnostics = new List<PluginDiagnostic>();
        PluginProfileEntry[] enabled = profile.Where(static entry => entry.Enabled).ToArray();

        foreach (IGrouping<PluginEntryId, PluginProfileEntry> duplicate in enabled
                     .GroupBy(static entry => entry.EntryId)
                     .Where(static group => group.Count() > 1))
        {
            diagnostics.Add(
                PluginDiagnostic.Error(
                    "ZPL0100",
                    duplicate.Key,
                    $"Profile contains duplicate entry ID '{duplicate.Key}'."));
        }

        foreach (PluginProfileEntry entry in enabled)
        {
            diagnostics.AddRange(PluginManifestValidator.Validate(entry, hostApi));
        }

        if (diagnostics.Any(static diagnostic => diagnostic.Severity == PluginDiagnosticSeverity.Error))
        {
            throw new PluginCompositionException(diagnostics);
        }

        ImmutableDictionary<PluginEntryId, PluginGraphNode> nodes = enabled
            .ToImmutableDictionary(
                static entry => entry.EntryId,
                static entry => new PluginGraphNode(entry));
        var pending = enabled.ToDictionary(
            static entry => entry.EntryId,
            static _ => new List<PluginPendingReason>());
        var edges = new List<PluginGraphEdge>();
        IReadOnlyDictionary<PluginId, PluginProfileEntry[]> pluginProviders = enabled
            .GroupBy(static entry => entry.Manifest.Id)
            .ToDictionary(static group => group.Key, static group => group.ToArray());
        IReadOnlyDictionary<CapabilityId, PluginProfileEntry[]> capabilityProviders = enabled
            .SelectMany(static entry => entry.Manifest.Provides.Select(capability =>
                new KeyValuePair<CapabilityId, PluginProfileEntry>(capability.Id, entry)))
            .GroupBy(static pair => pair.Key, static pair => pair.Value)
            .ToDictionary(static group => group.Key, static group => group.ToArray());

        foreach (PluginProfileEntry consumer in enabled)
        {
            foreach (PluginDependency dependency in consumer.Manifest.Dependencies)
            {
                if (dependency.Kind == PluginDependencyKind.Development && !development)
                {
                    continue;
                }

                PluginProfileEntry[] providers = pluginProviders
                    .GetValueOrDefault(dependency.PluginId, [])
                    .Where(candidate =>
                        dependency.Version.Satisfies(candidate.Manifest.Version) &&
                        (dependency.EntryId is null || candidate.EntryId == dependency.EntryId.Value))
                    .ToArray();

                bool required = dependency.Kind != PluginDependencyKind.Optional;
                if (providers.Length != 1)
                {
                    if (required)
                    {
                        pending[consumer.EntryId].Add(
                            new PluginPendingReason(
                                providers.Length == 0 ? "missing-plugin" : "ambiguous-plugin",
                                $"Dependency '{dependency.PluginId}' resolved to {providers.Length} entries."));
                    }

                    continue;
                }

                edges.Add(
                    new PluginGraphEdge(
                        providers[0].EntryId,
                        consumer.EntryId,
                        required,
                        required,
                        $"plugin:{dependency.PluginId}"));
            }

            foreach (CapabilityRequirement requirement in consumer.Manifest.Requires)
            {
                PluginProfileEntry[] providers = capabilityProviders
                    .GetValueOrDefault(requirement.Id, []);
                bool required = requirement.Kind == CapabilityRequirementKind.Required;
                if (providers.Length != 1)
                {
                    if (required)
                    {
                        pending[consumer.EntryId].Add(
                            new PluginPendingReason(
                                providers.Length == 0 ? "missing-capability" : "ambiguous-capability",
                                $"Capability '{requirement.Id}' resolved to {providers.Length} providers."));
                    }

                    continue;
                }

                edges.Add(
                    new PluginGraphEdge(
                        providers[0].EntryId,
                        consumer.EntryId,
                        required,
                        required || requirement.ChangePolicy == OptionalCapabilityChangePolicy.ReloadConsumer,
                        $"capability:{requirement.Id}"));
            }
        }

        IReadOnlyList<PluginEntryId>? cycle;
        while ((cycle = FindRequiredCycle(nodes.Keys, edges)) is not null)
        {
            foreach (PluginEntryId entry in cycle.Distinct())
            {
                pending[entry].Add(
                    new PluginPendingReason(
                        "dependency-cycle",
                        $"Required dependency cycle: {string.Join(" -> ", cycle)}"));
            }

            edges.RemoveAll(edge =>
                edge.IsRequired &&
                cycle.Contains(edge.Provider) &&
                cycle.Contains(edge.Consumer));
        }

        bool changed;
        do
        {
            changed = false;
            foreach (PluginGraphEdge edge in edges.Where(static edge => edge.IsRequired))
            {
                if (pending[edge.Provider].Count != 0 && pending[edge.Consumer].Count == 0)
                {
                    pending[edge.Consumer].Add(
                        new PluginPendingReason(
                            "provider-pending",
                            $"Provider '{edge.Provider}' is pending ({edge.Reason})."));
                    changed = true;
                }
            }
        }
        while (changed);

        HashSet<PluginEntryId> active = pending
            .Where(static pair => pair.Value.Count == 0)
            .Select(static pair => pair.Key)
            .ToHashSet();
        ImmutableArray<PluginEntryId> order = TopologicalOrder(active, edges);

        return new PluginDependencyGraph(
            nodes,
            [.. edges],
            order,
            pending
                .Where(static pair => pair.Value.Count != 0)
                .ToImmutableDictionary(
                    static pair => pair.Key,
                    static pair => pair.Value.ToImmutableArray()),
            diagnostics);
    }

    public IReadOnlySet<PluginEntryId> GetReloadClosure(IEnumerable<PluginEntryId> changed)
    {
        var closure = changed.ToHashSet();
        var queue = new Queue<PluginEntryId>(closure);
        while (queue.TryDequeue(out PluginEntryId provider))
        {
            foreach (PluginEntryId consumer in _edges
                         .Where(edge => edge.Provider == provider && edge.IsReloadDependency)
                         .Select(static edge => edge.Consumer))
            {
                if (closure.Add(consumer))
                {
                    queue.Enqueue(consumer);
                }
            }
        }

        return closure;
    }

    private static IReadOnlyList<PluginEntryId>? FindRequiredCycle(
        IEnumerable<PluginEntryId> nodes,
        IReadOnlyList<PluginGraphEdge> edges)
    {
        var adjacency = edges
            .Where(static edge => edge.IsRequired)
            .GroupBy(static edge => edge.Provider)
            .ToDictionary(
                static group => group.Key,
                static group => group.Select(static edge => edge.Consumer).ToArray());
        var states = new Dictionary<PluginEntryId, int>();
        var stack = new List<PluginEntryId>();

        foreach (PluginEntryId node in nodes.OrderBy(static id => id.Value, StringComparer.Ordinal))
        {
            if (Visit(node, adjacency, states, stack, out IReadOnlyList<PluginEntryId>? cycle))
            {
                return cycle;
            }
        }

        return null;
    }

    private static bool Visit(
        PluginEntryId node,
        IReadOnlyDictionary<PluginEntryId, PluginEntryId[]> adjacency,
        Dictionary<PluginEntryId, int> states,
        List<PluginEntryId> stack,
        out IReadOnlyList<PluginEntryId>? cycle)
    {
        if (states.TryGetValue(node, out int state))
        {
            if (state == 1)
            {
                int start = stack.IndexOf(node);
                cycle = [.. stack.Skip(start), node];
                return true;
            }

            cycle = null;
            return false;
        }

        states[node] = 1;
        stack.Add(node);
        if (adjacency.TryGetValue(node, out PluginEntryId[]? consumers))
        {
            foreach (PluginEntryId consumer in consumers.OrderBy(static id => id.Value, StringComparer.Ordinal))
            {
                if (Visit(consumer, adjacency, states, stack, out cycle))
                {
                    return true;
                }
            }
        }

        stack.RemoveAt(stack.Count - 1);
        states[node] = 2;
        cycle = null;
        return false;
    }

    private static ImmutableArray<PluginEntryId> TopologicalOrder(
        HashSet<PluginEntryId> active,
        IReadOnlyList<PluginGraphEdge> edges)
    {
        IReadOnlyList<PluginGraphEdge> orderingEdges = BuildOrderingEdges(active, edges);
        var indegree = active.ToDictionary(static entry => entry, static _ => 0);
        foreach (PluginGraphEdge edge in orderingEdges)
        {
            indegree[edge.Consumer]++;
        }

        var ready = new SortedSet<PluginEntryId>(
            indegree.Where(static pair => pair.Value == 0).Select(static pair => pair.Key),
            PluginEntryIdComparer.Instance);
        var result = ImmutableArray.CreateBuilder<PluginEntryId>(active.Count);
        while (ready.Count != 0)
        {
            PluginEntryId provider = ready.Min;
            ready.Remove(provider);
            result.Add(provider);
            foreach (PluginGraphEdge edge in orderingEdges.Where(edge => edge.Provider == provider))
            {
                if (--indegree[edge.Consumer] == 0)
                {
                    ready.Add(edge.Consumer);
                }
            }
        }

        if (result.Count != active.Count)
        {
            throw new InvalidOperationException("Active plugin graph remained cyclic after cycle isolation.");
        }

        return result.MoveToImmutable();
    }

    private static IReadOnlyList<PluginGraphEdge> BuildOrderingEdges(
        IReadOnlySet<PluginEntryId> active,
        IReadOnlyList<PluginGraphEdge> edges)
    {
        var result = edges
            .Where(edge => edge.IsRequired &&
                           active.Contains(edge.Provider) &&
                           active.Contains(edge.Consumer))
            .ToList();
        foreach (PluginGraphEdge optional in edges
                     .Where(edge => !edge.IsRequired &&
                                    active.Contains(edge.Provider) &&
                                    active.Contains(edge.Consumer))
                     .OrderBy(static edge => edge.Provider.Value, StringComparer.Ordinal)
                     .ThenBy(static edge => edge.Consumer.Value, StringComparer.Ordinal)
                     .ThenBy(static edge => edge.Reason, StringComparer.Ordinal))
        {
            if (optional.Provider == optional.Consumer ||
                HasPath(optional.Consumer, optional.Provider, result))
            {
                continue;
            }
            result.Add(optional);
        }
        return result;
    }

    private static bool HasPath(
        PluginEntryId start,
        PluginEntryId target,
        IReadOnlyList<PluginGraphEdge> edges)
    {
        var visited = new HashSet<PluginEntryId>();
        var pending = new Stack<PluginEntryId>();
        pending.Push(start);
        while (pending.TryPop(out PluginEntryId current))
        {
            if (!visited.Add(current)) continue;
            if (current == target) return true;
            foreach (PluginEntryId next in edges
                         .Where(edge => edge.Provider == current)
                         .Select(static edge => edge.Consumer))
            {
                pending.Push(next);
            }
        }
        return false;
    }

    private sealed class PluginEntryIdComparer : IComparer<PluginEntryId>
    {
        public static PluginEntryIdComparer Instance { get; } = new();
        public int Compare(PluginEntryId x, PluginEntryId y) =>
            string.Compare(x.Value, y.Value, StringComparison.Ordinal);
    }
}

public sealed record PluginGraphNode(PluginProfileEntry Entry);

public sealed record PluginGraphEdge(
    PluginEntryId Provider,
    PluginEntryId Consumer,
    bool IsRequired,
    bool IsReloadDependency,
    string Reason);

public sealed record PluginPendingReason(string Code, string Message);

public sealed class PluginCompositionException(IReadOnlyList<PluginDiagnostic> diagnostics)
    : InvalidOperationException(
        string.Join(Environment.NewLine, diagnostics.Select(static diagnostic =>
            $"{diagnostic.Code}: {diagnostic.Message}")))
{
    public IReadOnlyList<PluginDiagnostic> Diagnostics { get; } = diagnostics;
}
