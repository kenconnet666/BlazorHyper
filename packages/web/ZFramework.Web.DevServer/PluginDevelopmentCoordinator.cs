using System.Collections.Immutable;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web.DevServer;

public sealed class PluginDevelopmentCoordinator
{
    private readonly PluginGenerationManager _generations;
    private readonly IPluginBuildRunner _buildRunner;
    private readonly string _stagingRoot;
    private readonly ImmutableDictionary<PluginEntryId, PluginDevelopmentDescriptor> _descriptors;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<PluginEntryId, PluginBuildResult> _activeBuilds = [];
    private readonly Queue<DevelopmentReloadEvent> _events = new();
    private readonly int _eventCapacity;
    private readonly PluginApplyOptions _applyOptions;

    public PluginDevelopmentCoordinator(
        PluginGenerationManager generations,
        IPluginBuildRunner buildRunner,
        string stagingRoot,
        IEnumerable<PluginDevelopmentDescriptor> descriptors,
        int eventCapacity = 100,
        PluginApplyOptions? applyOptions = null)
    {
        _generations = generations ?? throw new ArgumentNullException(nameof(generations));
        _buildRunner = buildRunner ?? throw new ArgumentNullException(nameof(buildRunner));
        _stagingRoot = Path.GetFullPath(stagingRoot);
        _descriptors = descriptors?.ToImmutableDictionary(static item => item.Template.EntryId) ??
                       throw new ArgumentNullException(nameof(descriptors));
        _eventCapacity = eventCapacity is > 0 and <= 10_000
            ? eventCapacity
            : throw new ArgumentOutOfRangeException(nameof(eventCapacity));
        _applyOptions = applyOptions ?? PluginApplyOptions.DevelopmentDefault;
    }

    public ValueTask<DevelopmentReloadEvent> InitializeAsync(
        CancellationToken cancellationToken = default) =>
        ReloadAsync(_descriptors.Keys, cancellationToken);

    public async ValueTask<DevelopmentReloadEvent> ReloadAsync(
        IEnumerable<PluginEntryId> requestedEntries,
        CancellationToken cancellationToken = default)
    {
        PluginEntryId[] requested = requestedEntries
            .Distinct()
            .OrderBy(static id => id.Value, StringComparer.Ordinal)
            .ToArray();
        if (requested.Length == 0)
        {
            throw new ArgumentException("At least one plugin entry is required.", nameof(requestedEntries));
        }

        foreach (PluginEntryId entry in requested)
        {
            if (!_descriptors.ContainsKey(entry))
            {
                throw new KeyNotFoundException($"Development plugin '{entry}' is not registered.");
            }
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Guid operation = Guid.NewGuid();
        DateTimeOffset started = DateTimeOffset.UtcNow;
        var builds = new List<PluginBuildResult>(requested.Length);
        try
        {
            foreach (PluginEntryId entry in requested)
            {
                PluginGeneration next = _generations.Current.Fibers.TryGetValue(entry, out PluginFiber? fiber)
                    ? fiber.Owner.Generation.Next()
                    : new PluginGeneration(1);
                builds.Add(
                    await _buildRunner.BuildAsync(
                            _descriptors[entry],
                            next,
                            _stagingRoot,
                            cancellationToken)
                        .ConfigureAwait(false));
            }

            PluginBuildResult? failed = builds.FirstOrDefault(static build => !build.Succeeded);
            if (failed is not null)
            {
                return Record(
                    DevelopmentReloadStatus.Rejected,
                    [],
                    $"Build failed for '{failed.EntryId}': {failed.Failure}");
            }

            var candidateBuilds = new Dictionary<PluginEntryId, PluginBuildResult>(_activeBuilds);
            foreach (PluginBuildResult build in builds)
            {
                candidateBuilds[build.EntryId] = build;
            }

            if (candidateBuilds.Count != _descriptors.Count)
            {
                return Record(
                    DevelopmentReloadStatus.Rejected,
                    [],
                    "All development plugins must be built before applying the first composition.");
            }

            try
            {
                PluginApplyResult applied = await _generations.ApplyAsync(
                        candidateBuilds.Values.Select(static build => build.Profile!).ToArray(),
                        candidateBuilds.Values.Select(static build => build.Source!).ToArray(),
                        _applyOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                foreach (PluginBuildResult build in builds)
                {
                    _activeBuilds[build.EntryId] = build;
                }

                string? retirementFailures = applied.RetirementFailures.Count == 0
                    ? null
                    : string.Join(
                        Environment.NewLine,
                        applied.RetirementFailures.Select(static failure =>
                            $"{failure.Owner}: {failure.Failure}"));
                return Record(
                    DevelopmentReloadStatus.Applied,
                    applied.Affected,
                    retirementFailures);
            }
            catch (Exception exception)
            {
                return Record(DevelopmentReloadStatus.Rejected, [], exception.ToString());
            }
        }
        finally
        {
            _gate.Release();
        }

        DevelopmentReloadEvent Record(
            DevelopmentReloadStatus status,
            IReadOnlyList<PluginEntryId> affected,
            string? failure)
        {
            var entry = new DevelopmentReloadEvent(
                operation,
                started,
                DateTimeOffset.UtcNow,
                requested,
                status,
                _generations.Current.Revision,
                affected,
                failure,
                builds);
            _events.Enqueue(entry);
            while (_events.Count > _eventCapacity)
            {
                _events.Dequeue();
            }

            return entry;
        }
    }

    public PluginDevelopmentSnapshot Snapshot() => new(
        _generations.Current.Revision,
        _activeBuilds.Keys.OrderBy(static id => id.Value, StringComparer.Ordinal).ToArray(),
        _events.Reverse().ToArray());
}
