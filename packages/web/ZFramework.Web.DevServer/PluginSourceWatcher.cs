using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZFramework.Abstractions;

namespace ZFramework.Web.DevServer;

public sealed class PluginSourceWatcher : BackgroundService
{
    private readonly PluginDevelopmentCoordinator _coordinator;
    private readonly IReadOnlyList<PluginDevelopmentDescriptor> _descriptors;
    private readonly TimeSpan _debounce;
    private readonly ILogger<PluginSourceWatcher> _logger;
    private readonly Channel<PluginEntryId> _changes = Channel.CreateUnbounded<PluginEntryId>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly List<FileSystemWatcher> _watchers = [];

    public PluginSourceWatcher(
        PluginDevelopmentCoordinator coordinator,
        IReadOnlyList<PluginDevelopmentDescriptor> descriptors,
        PluginDevelopmentOptions options,
        ILogger<PluginSourceWatcher> logger)
    {
        _coordinator = coordinator;
        _descriptors = descriptors;
        _debounce = options.Debounce;
        _logger = logger;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        RegisterWatchers();
        DevelopmentReloadEvent initial = await _coordinator.InitializeAsync(cancellationToken)
            .ConfigureAwait(false);
        Log(initial);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await _changes.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
        {
            var batch = new HashSet<PluginEntryId>();
            while (_changes.Reader.TryRead(out PluginEntryId entry))
            {
                batch.Add(entry);
            }

            await Task.Delay(_debounce, stoppingToken).ConfigureAwait(false);
            while (_changes.Reader.TryRead(out PluginEntryId entry))
            {
                batch.Add(entry);
            }

            DevelopmentReloadEvent result = await _coordinator.ReloadAsync(batch, stoppingToken)
                .ConfigureAwait(false);
            Log(result);
        }
    }

    private void Log(DevelopmentReloadEvent result)
    {
        foreach (PluginBuildResult build in result.Builds)
        {
            _logger.LogDebug(
                "Plugin build {EntryId} succeeded={Succeeded} duration={Duration}. {Output}",
                build.EntryId,
                build.Succeeded,
                build.Duration,
                build.Output);
        }
        if (result.Status == DevelopmentReloadStatus.Applied)
        {
            _logger.LogInformation(
                "Applied development plugin reload {OperationId} at revision {Revision}: {Entries}",
                result.OperationId,
                result.ActiveRevision,
                string.Join(", ", result.Affected));
            if (result.Failure is not null)
            {
                _logger.LogWarning(
                    "Development plugin reload {OperationId} applied with retirement failures: {Failure}",
                    result.OperationId,
                    result.Failure);
            }
        }
        else
        {
            _logger.LogWarning(
                "Rejected development plugin reload {OperationId} at revision {Revision}: {Failure}",
                result.OperationId,
                result.ActiveRevision,
                result.Failure);
        }
    }

    private void RegisterWatchers()
    {
        foreach (PluginDevelopmentDescriptor descriptor in _descriptors)
        {
            string directory = Path.GetDirectoryName(descriptor.FullProjectPath)!;
            var watcher = new FileSystemWatcher(directory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                Filter = "*.*",
                EnableRaisingEvents = true
            };
            FileSystemEventHandler onChange = (_, args) => QueueIfRelevant(descriptor, args.FullPath);
            RenamedEventHandler onRename = (_, args) => QueueIfRelevant(descriptor, args.FullPath);
            watcher.Changed += onChange;
            watcher.Created += onChange;
            watcher.Deleted += onChange;
            watcher.Renamed += onRename;
            _watchers.Add(watcher);
        }
    }

    public override void Dispose()
    {
        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.Dispose();
        }

        _watchers.Clear();
        base.Dispose();
    }

    private void QueueIfRelevant(PluginDevelopmentDescriptor descriptor, string path)
    {
        if (path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
            path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ReloadClassification classification = ReloadClassifier.Classify(path, isLivePlugin: true, isHostProject: false);
        if (classification.Level is ReloadLevel.PluginGenerationSwap or ReloadLevel.CompositionReload)
        {
            _changes.Writer.TryWrite(descriptor.Template.EntryId);
        }
    }
}
