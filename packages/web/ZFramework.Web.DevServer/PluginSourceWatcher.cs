using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using ZFramework.Abstractions;

namespace ZFramework.Web.DevServer;

public sealed class PluginSourceWatcher : BackgroundService
{
    private readonly PluginDevelopmentCoordinator _coordinator;
    private readonly IReadOnlyList<PluginDevelopmentDescriptor> _descriptors;
    private readonly TimeSpan _debounce;
    private readonly Channel<PluginEntryId> _changes = Channel.CreateUnbounded<PluginEntryId>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly List<FileSystemWatcher> _watchers = [];

    public PluginSourceWatcher(
        PluginDevelopmentCoordinator coordinator,
        IReadOnlyList<PluginDevelopmentDescriptor> descriptors,
        TimeSpan? debounce = null)
    {
        _coordinator = coordinator;
        _descriptors = descriptors;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(150);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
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

        await _coordinator.InitializeAsync(stoppingToken).ConfigureAwait(false);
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

            await _coordinator.ReloadAsync(batch, stoppingToken).ConfigureAwait(false);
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
