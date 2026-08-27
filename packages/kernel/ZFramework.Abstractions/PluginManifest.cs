using System.Text.Json.Nodes;

namespace ZFramework.Abstractions;

public enum PluginGrade
{
    LivePlugin,
    HostPlugin
}

public enum PluginDependencyKind
{
    Required,
    Optional,
    Development
}

public sealed record PluginDependency(
    PluginId PluginId,
    SemanticVersionRange Version,
    PluginDependencyKind Kind,
    PluginEntryId? EntryId = null);

public sealed record PluginPackageSignature(
    string Algorithm,
    string Signer,
    string Value);

public sealed record PluginManifest(
    PluginId Id,
    SemanticVersion Version,
    SemanticVersionRange HostApi,
    string EntryAssembly,
    string EntryType,
    PluginGrade Grade,
    IReadOnlyList<PluginDependency> Dependencies,
    IReadOnlyList<CapabilityDeclaration> Provides,
    IReadOnlyList<CapabilityRequirement> Requires,
    ContentHash ContentHash,
    PluginPackageSignature? Signature = null)
{
    public ContentHash? GeneratedSourceHash { get; init; }
}

public sealed record PluginProfileEntry(
    PluginEntryId EntryId,
    PluginManifest Manifest,
    bool Enabled,
    JsonObject Configuration);
