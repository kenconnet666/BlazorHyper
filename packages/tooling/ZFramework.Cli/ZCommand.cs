using System.Diagnostics;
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
                "mcp" => await McpAsync(args[1..], output, cancellationToken),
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
            throw new ArgumentException(
                "Usage: z plugin new|pack|verify|trust|install|upgrade|enable|disable|rollback|list|inspect|doctor ...");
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
            if (args.Length < 3)
            {
                throw new ArgumentException(
                    "Usage: z plugin pack <DIRECTORY> <ARCHIVE> [--signer ID --signing-key PEM]");
            }
            PluginPackResult packed = await PluginPackager.PackAsync(
                args[1],
                args[2],
                GetOption(args, "--signer"),
                GetOption(args, "--signing-key"),
                cancellationToken);
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                archive = packed.Archive,
                pluginId = packed.Manifest.Id.Value,
                version = packed.Manifest.Version.Value,
                contentHash = packed.Manifest.ContentHash.Value,
                generatedSourceHash = packed.Manifest.GeneratedSourceHash?.Value,
                signed = packed.Manifest.Signature is not null,
                packed.FileCount,
                packed.ExpandedBytes
            }));
            return 0;
        }

        if (args[0] == "verify")
        {
            if (args.Length < 2)
            {
                throw new ArgumentException(
                    "Usage: z plugin verify <DIRECTORY|ARCHIVE> [--production --trusted-key PEM]");
            }
            PluginVerifyResult verified = await PluginPackager.VerifyAsync(
                args[1],
                HasFlag(args, "--production"),
                GetOption(args, "--trusted-key"),
                cancellationToken);
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                valid = true,
                package = verified.Package,
                pluginId = verified.Manifest.Id.Value,
                version = verified.Manifest.Version.Value,
                contentHash = verified.Manifest.ContentHash.Value,
                generatedSourceHash = verified.Manifest.GeneratedSourceHash?.Value,
                signer = verified.Manifest.Signature?.Signer,
                verified.FileCount,
                verified.ExpandedBytes
            }));
            return 0;
        }

        string storePath = Path.GetFullPath(
            GetOption(args, "--store") ?? Path.Combine(Environment.CurrentDirectory, "plugin-store"));
        var store = new PluginStore(storePath);
        if (args[0] == "trust")
        {
            if (args.Length < 2)
            {
                throw new ArgumentException(
                    "Usage: z plugin trust add <SIGNER> <PUBLIC_KEY> --store PATH | remove <SIGNER> | list");
            }
            switch (args[1])
            {
                case "add" when args.Length >= 4:
                    await store.Trust.AddAsync(args[2], args[3], cancellationToken);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        trusted = args[2],
                        store = storePath
                    }));
                    return 0;
                case "remove" when args.Length >= 3:
                    store.Trust.Remove(args[2]);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        removed = args[2],
                        store = storePath
                    }));
                    return 0;
                case "list":
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        store = storePath,
                        signers = store.Trust.List()
                    }));
                    return 0;
                default:
                    throw new ArgumentException(
                        "Usage: z plugin trust add <SIGNER> <PUBLIC_KEY> --store PATH | remove <SIGNER> | list");
            }
        }

        if (args[0] == "install")
        {
            if (args.Length < 2 || GetOption(args, "--entry") is not { } entryId)
            {
                throw new ArgumentException(
                    "Usage: z plugin install <ARCHIVE> --entry ID --store PATH [--enable] [--development]");
            }
            InstalledPluginPackage installed = await store.InstallAsync(
                args[1],
                entryId,
                enable: HasFlag(args, "--enable"),
                development: HasFlag(args, "--development"),
                cancellationToken: cancellationToken);
            await output.WriteLineAsync(PackageJson(installed, entryId));
            return 0;
        }

        if (args[0] == "upgrade")
        {
            if (args.Length < 3)
            {
                throw new ArgumentException(
                    "Usage: z plugin upgrade <ENTRY> <ARCHIVE> --store PATH [--development]");
            }
            InstalledPluginPackage installed = await store.UpgradeAsync(
                args[1],
                args[2],
                development: HasFlag(args, "--development"),
                cancellationToken);
            await output.WriteLineAsync(PackageJson(installed, args[1]));
            return 0;
        }

        if (args[0] is "enable" or "disable")
        {
            if (args.Length < 2)
            {
                throw new ArgumentException(
                    $"Usage: z plugin {args[0]} <ENTRY> --store PATH");
            }
            PluginStoreProfile profile = await store.SetEnabledAsync(
                args[1],
                args[0] == "enable",
                cancellationToken);
            await output.WriteLineAsync(ProfileJson(profile));
            return 0;
        }

        if (args[0] == "rollback")
        {
            PluginStoreProfile profile = await store.RollbackAsync(cancellationToken);
            await output.WriteLineAsync(ProfileJson(profile));
            return 0;
        }

        if (args[0] == "list")
        {
            await output.WriteLineAsync(ProfileJson(
                await store.ReadActiveProfileAsync(cancellationToken)));
            return 0;
        }

        if (args[0] == "inspect")
        {
            if (args.Length < 2)
            {
                throw new ArgumentException("Usage: z plugin inspect <ENTRY> --store PATH");
            }
            PluginStoreProfileEntry entry = await store.InspectAsync(args[1], cancellationToken);
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                entryId = entry.EntryId.Value,
                pluginId = entry.PluginId.Value,
                version = entry.Version.Value,
                contentHash = entry.ContentHash.Value,
                entry.Enabled,
                configuration = entry.Configuration
            }));
            return 0;
        }

        if (args[0] == "doctor")
        {
            PluginStoreDoctorResult result = await store.DoctorAsync(
                production: !HasFlag(args, "--development"),
                cancellationToken);
            await output.WriteLineAsync(JsonSerializer.Serialize(result));
            return result.Healthy ? 0 : 2;
        }

        throw new ArgumentException($"Unknown plugin command '{args[0]}'.");
    }

    private static string PackageJson(InstalledPluginPackage package, string entryId) =>
        JsonSerializer.Serialize(new
        {
            entryId,
            pluginId = package.Manifest.Id.Value,
            version = package.Manifest.Version.Value,
            contentHash = package.Manifest.ContentHash.Value,
            signer = package.Manifest.Signature?.Signer,
            archive = package.ArchivePath,
            stage = package.StagePath,
            package.FileCount,
            package.ExpandedBytes
        });

    private static string ProfileJson(PluginStoreProfile profile) =>
        JsonSerializer.Serialize(new
        {
            profile.Revision,
            profile.CreatedAt,
            entries = profile.Entries.Select(static entry => new
            {
                entryId = entry.EntryId.Value,
                pluginId = entry.PluginId.Value,
                version = entry.Version.Value,
                contentHash = entry.ContentHash.Value,
                entry.Enabled,
                configuration = entry.Configuration
            })
        });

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
            ["BlazorHyper__DevReflection__Mode"] = reflection,
            ["DOTNET_WATCH_RESTART_ON_RUDE_EDIT"] = "1"
        };
        ProcessResult result = await RunProcessAsync(
            "dotnet",
            ["watch", "--project", Path.GetFullPath(project), "run"],
            cancellationToken,
            environment,
            inheritIo: true);
        return result.ExitCode;
    }

    private static async Task<int> McpAsync(
        string[] args,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (args.Length < 2 || args[0] != "serve" || GetOption(args, "--transport") != "stdio")
        {
            throw new ArgumentException(
                "Usage: z mcp serve --transport stdio [--connect http://127.0.0.1:5076/mcp]");
        }

        string endpointValue = GetOption(args, "--connect") ??
                               Environment.GetEnvironmentVariable("BLAZORHYPER_MCP_URL") ??
                               "http://127.0.0.1:5076/mcp";
        if (!Uri.TryCreate(endpointValue, UriKind.Absolute, out Uri? endpoint))
        {
            throw new ArgumentException($"Invalid MCP endpoint '{endpointValue}'.");
        }
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        await new McpStdioProxy(http).RunAsync(
            Console.In,
            output,
            endpoint,
            cancellationToken);
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static bool HasFlag(string[] args, string name) =>
        Array.IndexOf(args, name) >= 0;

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
        z plugin pack <DIRECTORY> <ARCHIVE> [--signer ID --signing-key PEM]
        z plugin verify <DIRECTORY|ARCHIVE> [--production --trusted-key PEM]
        z plugin trust add <SIGNER> <PUBLIC_KEY> --store PATH
        z plugin install <ARCHIVE> --entry ID --store PATH [--enable]
        z plugin upgrade <ENTRY> <ARCHIVE> --store PATH
        z plugin enable|disable <ENTRY> --store PATH
        z plugin rollback|list|doctor --store PATH
        z plugin inspect <ENTRY> --store PATH
        z view new <Name> [--output FILE]
        z component new <Name> [--output FILE]
        z dev --project PATH [--reflection off|inspect|invoke]
        z mcp serve --transport stdio [--connect http://127.0.0.1:5076/mcp]
        """;

    private sealed record ProcessResult(int ExitCode, string Output);
}
