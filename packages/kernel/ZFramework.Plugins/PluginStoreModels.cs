using System.Text.Json.Nodes;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public sealed record PluginStoreProfileEntry(
    PluginEntryId EntryId,
    PluginId PluginId,
    SemanticVersion Version,
    ContentHash ContentHash,
    bool Enabled,
    JsonObject Configuration);

public sealed record PluginStoreProfile(
    long Revision,
    IReadOnlyList<PluginStoreProfileEntry> Entries,
    DateTimeOffset CreatedAt);

public sealed record InstalledPluginPackage(
    PluginManifest Manifest,
    string ArchivePath,
    string StagePath,
    int FileCount,
    long ExpandedBytes);

public sealed record PluginStoreRuntimeEntry(
    PluginProfileEntry Profile,
    PluginCandidateSource Source,
    string StagePath);

public sealed record PluginStoreDoctorResult(
    bool Healthy,
    long? ActiveRevision,
    long? LastKnownGoodRevision,
    IReadOnlyList<string> Diagnostics);
