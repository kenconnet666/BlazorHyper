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
            PluginManifest manifest = GeneratedPluginManifestLoader.LoadDirectory(stage, hash);
            if (!string.Equals(
                    manifest.EntryAssembly,
                    descriptor.EntryAssembly,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    manifest.EntryType,
                    descriptor.EntryType,
                    StringComparison.Ordinal))
            {
                return Failure(
                    $"Generated entry '{manifest.EntryAssembly}:{manifest.EntryType}' does not match " +
                    $"configured entry '{descriptor.EntryAssembly}:{descriptor.EntryType}'.");
            }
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
            PluginCandidateSource stagedSource = new(
                source.EntryId,
                async (owner, token) =>
                {
                    PluginInstance instance = await source.Load(owner, token).ConfigureAwait(false);
                    return instance with
                    {
                        Lifetime = new DevelopmentStageLifetime(instance.Lifetime, stage)
                    };
                });
            completed = true;
            return new PluginBuildResult(
                profile.EntryId,
                true,
                stage,
                profile,
                stagedSource,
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

    private sealed class DevelopmentStageLifetime(
        IAsyncDisposable? inner,
        string stagePath) : IAsyncDisposable
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }
            if (inner is not null)
            {
                await inner.DisposeAsync().ConfigureAwait(false);
            }

            for (int attempt = 1; attempt <= 10; attempt++)
            {
                try
                {
                    if (Directory.Exists(stagePath))
                    {
                        Directory.Delete(stagePath, recursive: true);
                    }
                    return;
                }
                catch (IOException) when (attempt != 10)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt)).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException) when (attempt != 10)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt)).ConfigureAwait(false);
                }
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
