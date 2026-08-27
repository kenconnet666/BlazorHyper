using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;

namespace BlazorHyper.Performance;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string outputPath = ResolveOutputPath(args);
        var metrics = new List<PerformanceMetric>();
        try
        {
            metrics.AddRange(await UiPerformanceScenarios.RunAsync().ConfigureAwait(false));
            metrics.AddRange(await RuntimePerformanceScenarios.RunAsync().ConfigureAwait(false));
            metrics.AddRange(await InfrastructurePerformanceScenarios.RunAsync().ConfigureAwait(false));

            var report = new PerformanceReport(
                DateTimeOffset.UtcNow,
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription,
                RuntimeInformation.ProcessArchitecture.ToString(),
                Environment.ProcessorCount,
                Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown",
                metrics);
            string? directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                    outputPath,
                    JsonSerializer.Serialize(report, JsonOptions))
                .ConfigureAwait(false);

            foreach (PerformanceMetric metric in metrics)
            {
                Console.WriteLine(
                    $"PASS {metric.Name,-34} {metric.ElapsedMilliseconds,10:N2} ms " +
                    $"{metric.OperationsPerSecond,14:N0} ops/s " +
                    $"allocated={metric.AllocatedBytes,12:N0}");
            }
            Console.WriteLine($"REPORT {Path.GetFullPath(outputPath)}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"FAIL {exception}");
            return 1;
        }
    }

    internal static async ValueTask<PerformanceMetric> MeasureAsync(
        string name,
        string workload,
        long operations,
        Func<ValueTask<IReadOnlyDictionary<string, object?>>> action)
    {
        RuntimeCounters before = RuntimeCounters.Capture();
        long started = Stopwatch.GetTimestamp();
        IReadOnlyDictionary<string, object?> facts = await action().ConfigureAwait(false);
        double elapsedMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        RuntimeCounters after = RuntimeCounters.Capture();
        return new PerformanceMetric(
            name,
            workload,
            operations,
            elapsedMilliseconds,
            elapsedMilliseconds == 0 ? 0 : operations / (elapsedMilliseconds / 1000d),
            after.AllocatedBytes - before.AllocatedBytes,
            after.ManagedBytes - before.ManagedBytes,
            after.Gen0 - before.Gen0,
            after.Gen1 - before.Gen1,
            after.Gen2 - before.Gen2,
            after.Threads - before.Threads,
            after.Handles - before.Handles,
            after.AssemblyLoadContexts - before.AssemblyLoadContexts,
            facts);
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string ResolveOutputPath(IReadOnlyList<string> args)
    {
        for (int index = 0; index < args.Count; index++)
        {
            if (args[index] == "--output" && index + 1 < args.Count)
            {
                return Path.GetFullPath(args[index + 1]);
            }
        }

        return Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "performance", "baseline.json"));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private sealed record RuntimeCounters(
        long AllocatedBytes,
        long ManagedBytes,
        int Gen0,
        int Gen1,
        int Gen2,
        int Threads,
        int Handles,
        int AssemblyLoadContexts)
    {
        public static RuntimeCounters Capture()
        {
            using Process process = Process.GetCurrentProcess();
            process.Refresh();
            int handles;
            try
            {
                handles = process.HandleCount;
            }
            catch (PlatformNotSupportedException)
            {
                handles = 0;
            }

            return new RuntimeCounters(
                GC.GetTotalAllocatedBytes(precise: true),
                GC.GetTotalMemory(forceFullCollection: false),
                GC.CollectionCount(0),
                GC.CollectionCount(1),
                GC.CollectionCount(2),
                process.Threads.Count,
                handles,
                AssemblyLoadContext.All.Count());
        }
    }
}

internal sealed record PerformanceReport(
    DateTimeOffset CapturedAt,
    string Framework,
    string OperatingSystem,
    string Architecture,
    int ProcessorCount,
    string HarnessVersion,
    IReadOnlyList<PerformanceMetric> Metrics);

internal sealed record PerformanceMetric(
    string Name,
    string Workload,
    long Operations,
    double ElapsedMilliseconds,
    double OperationsPerSecond,
    long AllocatedBytes,
    long ManagedBytesDelta,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    int ThreadDelta,
    int HandleDelta,
    int AssemblyLoadContextDelta,
    IReadOnlyDictionary<string, object?> Facts);
