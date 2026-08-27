using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web.DevServer;

public sealed record PluginDevelopmentDescriptor(
    PluginProfileEntry Template,
    string ProjectPath,
    string EntryAssembly,
    string EntryType,
    IReadOnlyList<string> SharedAssemblies)
{
    public string FullProjectPath { get; } = Path.GetFullPath(ProjectPath);
}

public sealed record PluginBuildResult(
    PluginEntryId EntryId,
    bool Succeeded,
    string StagePath,
    PluginProfileEntry? Profile,
    PluginCandidateSource? Source,
    TimeSpan Duration,
    string Output,
    string? Failure);

public interface IPluginBuildRunner
{
    ValueTask<PluginBuildResult> BuildAsync(
        PluginDevelopmentDescriptor descriptor,
        PluginGeneration generation,
        string stagingRoot,
        CancellationToken cancellationToken = default);
}

public enum DevelopmentReloadStatus
{
    Building,
    Applied,
    Rejected
}

public sealed record DevelopmentReloadEvent(
    Guid OperationId,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    IReadOnlyList<PluginEntryId> Requested,
    DevelopmentReloadStatus Status,
    long ActiveRevision,
    IReadOnlyList<PluginEntryId> Affected,
    string? Failure,
    IReadOnlyList<PluginBuildResult> Builds);

public sealed record PluginDevelopmentSnapshot(
    long ActiveRevision,
    IReadOnlyList<PluginEntryId> Entries,
    IReadOnlyList<DevelopmentReloadEvent> RecentEvents);
