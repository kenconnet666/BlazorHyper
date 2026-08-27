using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZFramework.Abstractions;
using ZFramework.DevReflection;
using ZFramework.Mcp;
using ZFramework.Observability;
using ZFramework.Plugins;

namespace ZFramework.Cli;

public static class ZCommand
{
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                await output.WriteLineAsync(Help());
                return 0;
            }

            return args[0] switch
            {
                "doctor" => await DoctorAsync(output, cancellationToken),
                "new" => await NewAsync(args[1..], output, cancellationToken),
                "plugin" => await PluginAsync(args[1..], output, cancellationToken),
                "view" => await ViewAsync(args[1..], output, cancellationToken),
                "component" => await ComponentAsync(args[1..], output, cancellationToken),
                "dev" => await DevAsync(args[1..], cancellationToken),
                "mcp" => await McpAsync(args[1..], cancellationToken),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'.")
            };
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync(exception.Message);
            return 1;
        }
    }

    private static async Task<int> DoctorAsync(TextWriter output, CancellationToken cancellationToken)
    {
        var checks = new Dictionary<string, object?>
        {
            ["frameworkVersion"] = typeof(PluginGenerationManager).Assembly.GetName().Version?.ToString(),
            ["runtime"] = Environment.Version.ToString(),
            ["os"] = Environment.OSVersion.ToString(),
            ["workingDirectory"] = Environment.CurrentDirectory,
            ["gitRepository"] = Directory.Exists(Path.Combine(Environment.CurrentDirectory, ".git")),
            ["solution"] = Directory.EnumerateFiles(Environment.CurrentDirectory, "*.slnx").FirstOrDefault()
        };
        ProcessResult dotnet = await RunProcessAsync("dotnet", ["--version"], cancellationToken);
        checks["dotnet"] = dotnet.ExitCode == 0 ? dotnet.Output.Trim() : null;
        checks["healthy"] = dotnet.ExitCode == 0 && Environment.Version.Major >= 11;
        await output.WriteLineAsync(JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }));
        return checks["healthy"] is true ? 0 : 2;
    }

    private static Task<int> NewAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        if (args.Length < 2 || args[0] != "app")
        {
            throw new ArgumentException("Usage: z new app <Name> [--output PATH] [--framework-root PATH]");
        }

        string name = ScaffoldGenerator.ValidateTypeName(args[1]);
        string destination = GetOption(args, "--output") ?? Path.Combine(Environment.CurrentDirectory, name);
        string? frameworkRoot = GetOption(args, "--framework-root");
        ScaffoldGenerator.CreateApp(name, destination, frameworkRoot);
        output.WriteLine($"Created app '{name}' at {Path.GetFullPath(destination)}");
        return Task.FromResult(0);
    }

    private static async Task<int> PluginAsync(
        string[] args,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (args.Length == 0)
        {
            throw new ArgumentException("Usage: z plugin new|pack|verify ...");
        }

        if (args[0] == "new")
        {
            if (args.Length < 2) throw new ArgumentException("Usage: z plugin new <Name> [--output PATH] [--framework-root PATH]");
            string name = ScaffoldGenerator.ValidateTypeName(args[1]);
            string destination = GetOption(args, "--output") ?? Path.Combine(Environment.CurrentDirectory, name);
            ScaffoldGenerator.CreatePlugin(name, destination, GetOption(args, "--framework-root"));
            await output.WriteLineAsync($"Created plugin '{name}' at {Path.GetFullPath(destination)}");
            return 0;
        }

        if (args[0] == "pack")
        {
            if (args.Length < 3) throw new ArgumentException("Usage: z plugin pack <DIRECTORY> <ARCHIVE>");
            string source = Path.GetFullPath(args[1]);
            string archive = Path.GetFullPath(args[2]);
            ContentHash hash = await PluginPackageVerifier.ComputeContentHashAsync(source, cancellationToken);
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            await using FileStream stream = new(archive, FileMode.Create, FileAccess.Write, FileShare.None);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false);
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                         .OrderBy(path => Path.GetRelativePath(source, path), StringComparer.Ordinal))
            {
                string relative = Path.GetRelativePath(source, file).Replace('\\', '/');
                ZipArchiveEntry entry = zip.CreateEntry(relative, CompressionLevel.Optimal);
                await using Stream target = entry.Open();
                await using FileStream input = File.OpenRead(file);
                await input.CopyToAsync(target, cancellationToken);
            }

            await output.WriteLineAsync(JsonSerializer.Serialize(new { archive, contentHash = hash.Value }));
            return 0;
        }

        if (args[0] == "verify")
        {
            if (args.Length < 2) throw new ArgumentException("Usage: z plugin verify <DIRECTORY>");
            ContentHash hash = await PluginPackageVerifier.ComputeContentHashAsync(args[1], cancellationToken);
            await output.WriteLineAsync(JsonSerializer.Serialize(new { valid = true, contentHash = hash.Value }));
            return 0;
        }

        throw new ArgumentException($"Unknown plugin command '{args[0]}'.");
    }

    private static Task<int> ViewAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        if (args.Length < 2 || args[0] != "new") throw new ArgumentException("Usage: z view new <Name> [--output PATH]");
        string name = ScaffoldGenerator.ValidateTypeName(args[1]);
        string path = GetOption(args, "--output") ?? Path.Combine(Environment.CurrentDirectory, $"{name}.cs");
        ScaffoldGenerator.CreateView(name, path);
        output.WriteLine($"Created view '{name}' at {Path.GetFullPath(path)}");
        return Task.FromResult(0);
    }

    private static Task<int> ComponentAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        if (args.Length < 2 || args[0] != "new") throw new ArgumentException("Usage: z component new <Name> [--output PATH]");
        string name = ScaffoldGenerator.ValidateTypeName(args[1]);
        if (!name.StartsWith('Z')) name = "Z" + name;
        string path = GetOption(args, "--output") ?? Path.Combine(Environment.CurrentDirectory, $"{name}.cs");
        ScaffoldGenerator.CreateComponent(name, path);
        output.WriteLine($"Created component '{name}' at {Path.GetFullPath(path)}");
        return Task.FromResult(0);
    }

    private static async Task<int> DevAsync(string[] args, CancellationToken cancellationToken)
    {
        string project = GetOption(args, "--project") ?? throw new ArgumentException("z dev requires --project PATH");
        string reflection = GetOption(args, "--reflection") ?? "off";
        var environment = new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["BlazorHyper__DevReflection__Mode"] = reflection
        };
        ProcessResult result = await RunProcessAsync(
            "dotnet",
            ["watch", "--project", Path.GetFullPath(project), "run"],
            cancellationToken,
            environment,
            inheritIo: true);
        return result.ExitCode;
    }

    private static async Task<int> McpAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length < 2 || args[0] != "serve" || GetOption(args, "--transport") != "stdio")
        {
            throw new ArgumentException("Usage: z mcp serve --transport stdio [--reflection off|inspect|invoke]");
        }

        DevReflectionMode mode = Enum.Parse<DevReflectionMode>(GetOption(args, "--reflection") ?? "off", true);
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Services.AddSingleton(new PluginGenerationManager(new SemanticVersion("0.1.0")));
        builder.Services.AddBlazorHyperMcpStdio(
            reflection: new DevReflectionOptions(
                mode,
                DevReflectionApprovalPolicy.TrustedLocal,
                true,
                true,
                TimeSpan.FromMinutes(10),
                TimeSpan.FromSeconds(30),
                1024 * 1024));
        await builder.Build().RunAsync(cancellationToken);
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static async Task<ProcessResult> RunProcessAsync(
        string file,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string?>? environment = null,
        bool inheritIo = false)
    {
        var start = new ProcessStartInfo
        {
            FileName = file,
            UseShellExecute = false,
            RedirectStandardOutput = !inheritIo,
            RedirectStandardError = !inheritIo
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        if (environment is not null)
        {
            foreach ((string key, string? value) in environment) start.Environment[key] = value;
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start '{file}'.");
        string stdout = inheritIo ? string.Empty : await process.StandardOutput.ReadToEndAsync(cancellationToken);
        string stderr = inheritIo ? string.Empty : await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return new ProcessResult(process.ExitCode, stdout + stderr);
    }

    private static string Help() => """
        z doctor
        z new app <Name> [--output PATH] [--framework-root PATH]
        z plugin new <Name> [--output PATH] [--framework-root PATH]
        z plugin pack <DIRECTORY> <ARCHIVE>
        z plugin verify <DIRECTORY>
        z view new <Name> [--output FILE]
        z component new <Name> [--output FILE]
        z dev --project PATH [--reflection off|inspect|invoke]
        z mcp serve --transport stdio [--reflection off|inspect|invoke]
        """;

    private sealed record ProcessResult(int ExitCode, string Output);
}
