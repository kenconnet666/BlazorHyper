namespace ZFramework.Web.DevServer;

public enum ReloadLevel
{
    ReactiveValue,
    RuntimeCssBinding,
    MetadataUpdate,
    PluginGenerationSwap,
    CompositionReload,
    HostGenerationRestart,
    MigrationGate
}

public sealed record ReloadClassification(
    ReloadLevel Level,
    string Reason,
    bool PreservesInstances);

public static class ReloadClassifier
{
    public static ReloadClassification Classify(
        string changedPath,
        bool isLivePlugin,
        bool isHostProject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(changedPath);
        string extension = Path.GetExtension(changedPath).ToLowerInvariant();
        string file = Path.GetFileName(changedPath).ToLowerInvariant();

        if (file.Contains("migration", StringComparison.Ordinal) ||
            changedPath.Contains("Migrations", StringComparison.OrdinalIgnoreCase))
        {
            return new(ReloadLevel.MigrationGate, "Database migration requires an explicit gate.", false);
        }

        if (extension is ".csproj" or ".props" or ".targets" or ".sln" or ".slnx")
        {
            return isLivePlugin && !isHostProject
                ? new(ReloadLevel.PluginGenerationSwap, "Plugin build graph or ABI changed.", false)
                : new(ReloadLevel.HostGenerationRestart, "Host build graph or root ABI changed.", false);
        }

        if (file is "plugin.json" or "plugin.manifest.json" or "profile.json")
        {
            return new(ReloadLevel.CompositionReload, "Plugin manifest/profile changed.", false);
        }

        if (extension is ".cs" or ".razor")
        {
            return isLivePlugin
                ? new(ReloadLevel.PluginGenerationSwap, "LivePlugin code changed.", false)
                : new(ReloadLevel.MetadataUpdate, "Host method/UI code can use .NET Metadata Update.", true);
        }

        if (extension is ".css" or ".scss" or ".json" or ".js" or ".svg")
        {
            return isLivePlugin
                ? new(ReloadLevel.PluginGenerationSwap, "Plugin-owned style/config/asset changed.", false)
                : new(ReloadLevel.MetadataUpdate, "Host-owned web asset changed.", true);
        }

        return isHostProject
            ? new(ReloadLevel.HostGenerationRestart, "Unclassified host input changed.", false)
            : new(ReloadLevel.PluginGenerationSwap, "Unclassified plugin input changed.", false);
    }
}
