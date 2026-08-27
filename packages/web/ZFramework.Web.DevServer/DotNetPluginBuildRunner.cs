using System.Diagnostics;
using System.Text;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web.DevServer;

public sealed class DotNetPluginBuildRunner : IPluginBuildRunner
{
    private const int MaximumOutputCharacters = 256 * 1024;

    public async ValueTask<PluginBuildResult> BuildAsync(
        PluginDevelopmentDescriptor descriptor,
        PluginGeneration generation,
        string stagingRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        string root = Path.GetFullPath(stagingRoot);
        string stage = Path.Combine(
            root,
            descriptor.Template.EntryId.Value,
            $"{generation.Value:D12}-{Guid.NewGuid():n}");
        Directory.CreateDirectory(stage);
        var output = new StringBuilder();
        var stopwatch = Stopwatch.StartNew();
        bool completed = false;

        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = Path.GetDirectoryName(descriptor.FullProjectPath)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(descriptor.FullProjectPath);
            start.ArgumentList.Add("--configuration");
            start.ArgumentList.Add("Debug");
            start.ArgumentList.Add("--no-restore");
            start.ArgumentList.Add("--output");
            start.ArgumentList.Add(stage);

            using Process process = Process.Start(start) ??
                                    throw new InvalidOperationException("Could not start dotnet build.");
            Task stdout = CopyBoundedAsync(process.StandardOutput, output, cancellationToken);
            Task stderr = CopyBoundedAsync(process.StandardError, output, cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                return Failure($"dotnet build exited with code {process.ExitCode}.");
            }

            ContentHash hash = await PluginPackageVerifier.ComputeContentHashAsync(stage, cancellationToken)
                .ConfigureAwait(false);
            PluginManifest manifest = descriptor.Template.Manifest with
            {
                EntryAssembly = descriptor.EntryAssembly,
                EntryType = descriptor.EntryType,
                ContentHash = hash
            };
            PluginProfileEntry profile = descriptor.Template with { Manifest = manifest };
            string entryAssembly = Path.Combine(stage, descriptor.EntryAssembly);
            if (!File.Exists(entryAssembly))
            {
                return Failure($"Build succeeded but entry assembly '{descriptor.EntryAssembly}' is missing.");
            }

            PluginCandidateSource source = PluginAssemblySource.Create(
                profile.EntryId,
                entryAssembly,
                descriptor.EntryType,
                descriptor.SharedAssemblies);
            completed = true;
            return new PluginBuildResult(
                profile.EntryId,
                true,
                stage,
                profile,
                source,
                stopwatch.Elapsed,
                output.ToString(),
                null);

            PluginBuildResult Failure(string reason) => new(
                descriptor.Template.EntryId,
                false,
                stage,
                null,
                null,
                stopwatch.Elapsed,
                output.ToString(),
                reason);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new PluginBuildResult(
                descriptor.Template.EntryId,
                false,
                stage,
                null,
                null,
                stopwatch.Elapsed,
                output.ToString(),
                exception.ToString());
        }
        finally
        {
            if (!completed && Directory.Exists(stage))
            {
                Directory.Delete(stage, recursive: true);
            }
        }
    }

    private static async Task CopyBoundedAsync(
        StreamReader reader,
        StringBuilder output,
        CancellationToken cancellationToken)
    {
        char[] buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
        {
            lock (output)
            {
                int remaining = MaximumOutputCharacters - output.Length;
                if (remaining > 0)
                {
                    output.Append(buffer, 0, Math.Min(read, remaining));
                }
            }
        }
    }
}
