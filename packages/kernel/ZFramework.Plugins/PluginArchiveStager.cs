using System.IO.Compression;
using ZFramework.Abstractions;

namespace ZFramework.Plugins;

public static class PluginArchiveStager
{
    public static async ValueTask<PluginStagedDirectory> StageAsync(
        string archivePath,
        string stagingRoot,
        PluginEntryId entryId,
        PluginGeneration generation,
        PluginPackagePolicy policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingRoot);
        ArgumentNullException.ThrowIfNull(policy);

        string archive = Path.GetFullPath(archivePath);
        if (!File.Exists(archive))
        {
            throw new FileNotFoundException("Plugin archive was not found.", archive);
        }

        string root = Path.GetFullPath(stagingRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Directory.CreateDirectory(root);
        string target = Path.Combine(
            root,
            entryId.Value,
            $"{generation.Value:D12}-{Guid.NewGuid():n}");
        string targetPrefix = target + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(target);
        bool completed = false;

        try
        {
            await using FileStream stream = new(
                archive,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (zip.Entries.Count > policy.MaximumFileCount)
            {
                throw new PluginPackageVerificationException(
                    $"Archive contains {zip.Entries.Count} entries; limit is {policy.MaximumFileCount}.");
            }

            long expandedBytes = 0;
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string normalized = entry.FullName.Replace('\\', '/');
                if (normalized.Length == 0)
                {
                    continue;
                }

                ValidateArchiveEntry(normalized, entry.ExternalAttributes);
                expandedBytes = checked(expandedBytes + entry.Length);
                if (expandedBytes > policy.MaximumExpandedBytes)
                {
                    throw new PluginPackageVerificationException(
                        $"Expanded archive exceeds {policy.MaximumExpandedBytes} bytes.");
                }

                string destination = Path.GetFullPath(
                    Path.Combine(target, normalized.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !destinations.Add(destination))
                {
                    throw new PluginPackageVerificationException(
                        $"Archive entry has an unsafe or duplicate path: '{entry.FullName}'.");
                }

                if (normalized.EndsWith('/', StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                string extension = Path.GetExtension(destination);
                if (!policy.AllowedExtensions.Contains(extension))
                {
                    throw new PluginPackageVerificationException(
                        $"Archive file extension '{extension}' is not allowed: '{entry.FullName}'.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using Stream input = entry.Open();
                await using FileStream output = new(
                    destination,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }

            completed = true;
            return new PluginStagedDirectory(target, archive, zip.Entries.Count, expandedBytes);
        }
        finally
        {
            if (!completed && Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
        }
    }

    private static void ValidateArchiveEntry(string path, int externalAttributes)
    {
        string checkedPath = path.EndsWith('/', StringComparison.Ordinal)
            ? path[..^1]
            : path;
        if (path.StartsWith('/', StringComparison.Ordinal) ||
            path.Contains(':', StringComparison.Ordinal) ||
            checkedPath.Split('/').Any(static segment => segment is "" or "." or ".."))
        {
            throw new PluginPackageVerificationException(
                $"Archive entry path is unsafe: '{path}'.");
        }

        int unixFileType = (externalAttributes >> 16) & 0xF000;
        if (unixFileType == 0xA000)
        {
            throw new PluginPackageVerificationException(
                $"Archive symbolic links are not allowed: '{path}'.");
        }
    }
}

public sealed record PluginStagedDirectory(
    string Path,
    string SourceArchive,
    int EntryCount,
    long ExpandedBytes);
