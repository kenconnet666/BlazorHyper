using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public static class PluginManifestValidator
{
    public static IReadOnlyList<PluginDiagnostic> Validate(
        PluginProfileEntry entry,
        SemanticVersion hostApi)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var diagnostics = new List<PluginDiagnostic>();
        PluginManifest manifest = entry.Manifest;

        if (string.IsNullOrWhiteSpace(entry.EntryId.Value))
        {
            diagnostics.Add(PluginDiagnostic.Error("ZPL0001", entry.EntryId, "Entry ID is missing."));
        }

        if (!manifest.HostApi.Satisfies(hostApi))
        {
            diagnostics.Add(
                PluginDiagnostic.Error(
                    "ZPL0002",
                    entry.EntryId,
                    $"Host API {hostApi} is outside plugin range {manifest.HostApi}."));
        }

        if (!IsSafeRelativeAssemblyPath(manifest.EntryAssembly))
        {
            diagnostics.Add(
                PluginDiagnostic.Error(
                    "ZPL0003",
                    entry.EntryId,
                    $"Entry assembly path '{manifest.EntryAssembly}' is not a safe relative DLL path."));
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryType) || manifest.EntryType.Length > 512)
        {
            diagnostics.Add(PluginDiagnostic.Error("ZPL0004", entry.EntryId, "Entry type is invalid."));
        }

        AddDuplicates(
            manifest.Dependencies.Select(static dependency =>
                $"{dependency.EntryId?.Value}|{dependency.PluginId.Value}|{dependency.Kind}"),
            "ZPL0005",
            "dependency",
            entry.EntryId,
            diagnostics);
        AddDuplicates(
            manifest.Provides.Select(static capability => capability.Id.ToString()),
            "ZPL0006",
            "provided capability",
            entry.EntryId,
            diagnostics);
        AddDuplicates(
            manifest.Requires.Select(static capability => capability.Id.ToString()),
            "ZPL0007",
            "required capability",
            entry.EntryId,
            diagnostics);

        HashSet<CapabilityId> provided = manifest.Provides.Select(static item => item.Id).ToHashSet();
        foreach (CapabilityRequirement requirement in manifest.Requires)
        {
            if (provided.Contains(requirement.Id))
            {
                diagnostics.Add(
                    PluginDiagnostic.Error(
                        "ZPL0008",
                        entry.EntryId,
                        $"A plugin cannot both provide and require '{requirement.Id}' in the same entry."));
            }
        }

        return diagnostics;
    }

    private static bool IsSafeRelativeAssemblyPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
            !string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string normalized = path.Replace('\\', '/');
        return normalized.Split('/').All(static segment =>
            segment.Length != 0 && segment is not "." and not "..");
    }

    private static void AddDuplicates(
        IEnumerable<string> values,
        string code,
        string label,
        PluginEntryId entry,
        List<PluginDiagnostic> diagnostics)
    {
        foreach (IGrouping<string, string> duplicate in values
                     .GroupBy(static value => value, StringComparer.Ordinal)
                     .Where(static group => group.Count() > 1))
        {
            diagnostics.Add(
                PluginDiagnostic.Error(
                    code,
                    entry,
                    $"Duplicate {label} declaration '{duplicate.Key}'."));
        }
    }
}

public enum PluginDiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed record PluginDiagnostic(
    string Code,
    PluginDiagnosticSeverity Severity,
    PluginEntryId? EntryId,
    string Message,
    IReadOnlyList<PluginEntryId>? Path = null)
{
    public static PluginDiagnostic Error(
        string code,
        PluginEntryId? entry,
        string message,
        IReadOnlyList<PluginEntryId>? path = null) =>
        new(code, PluginDiagnosticSeverity.Error, entry, message, path);
}
