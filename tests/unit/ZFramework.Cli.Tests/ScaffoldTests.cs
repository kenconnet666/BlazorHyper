using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.Plugins;
using ZFramework.Web;

namespace ZFramework.Cli.Tests;

public sealed class ScaffoldTests
{
    [Fact]
    public async Task Stdio_proxy_forwards_json_rpc_to_the_running_loopback_host()
    {
        const string request = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}";
        const string response = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[]}}";
        var handler = new RecordingHandler(response);
        using var client = new HttpClient(handler);
        var output = new StringWriter();
        var proxy = new McpStdioProxy(client);

        await proxy.RunAsync(
            new StringReader(request + Environment.NewLine),
            output,
            new Uri("http://127.0.0.1:5076/mcp"),
            TestContext.Current.CancellationToken);

        Assert.Equal(request, handler.RequestBody);
        Assert.Equal(response, output.ToString().Trim());
        await Assert.ThrowsAsync<ArgumentException>(() => proxy.RunAsync(
            TextReader.Null,
            TextWriter.Null,
            new Uri("https://example.com/mcp"),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task App_and_plugin_templates_build_against_the_current_framework()
    {
        await using var temporary = new TemporaryDirectory();
        string frameworkRoot = FindRepositoryRoot();
        string app = Path.Combine(temporary.Path, "AcmeApp");
        string plugin = Path.Combine(temporary.Path, "Orders");
        var output = new StringWriter();
        var error = new StringWriter();

        int newAppExit = await ZCommand.RunAsync(
            ["new", "app", "AcmeApp", "--output", app, "--framework-root", frameworkRoot],
            output,
            error,
            TestContext.Current.CancellationToken);
        Assert.True(newAppExit == 0, error.ToString());
        int pluginNewExit = await ZCommand.RunAsync(
            ["plugin", "new", "Orders", "--output", plugin, "--framework-root", frameworkRoot],
            output,
            error,
            TestContext.Current.CancellationToken);
        Assert.True(pluginNewExit == 0, error.ToString());

        Assert.Equal(0, await BuildAsync(Path.Combine(app, "AcmeApp.slnx")));
        Assert.Equal(0, await BuildAsync(Path.Combine(plugin, "Orders.csproj")));
        string homePage = await File.ReadAllTextAsync(
            Path.Combine(app, "apps", "web", "Components", "Pages", "HomePage.cs"),
            TestContext.Current.CancellationToken);
        Assert.Contains("[ZRoute(\"/\"", homePage, StringComparison.Ordinal);
        Assert.Contains("IZRoutePage<HomeState>", homePage, StringComparison.Ordinal);
        Assert.Contains("state.Count", homePage, StringComparison.Ordinal);
        Assert.DoesNotContain(".Value", homePage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(app, "apps", "web", "Components", "Pages", "Home.razor")));
        string pluginProject = await File.ReadAllTextAsync(
            Path.Combine(plugin, "Orders.csproj"),
            TestContext.Current.CancellationToken);
        Assert.Contains("<BlazorHyperPluginGrade>LivePlugin</BlazorHyperPluginGrade>", pluginProject, StringComparison.Ordinal);
        Assert.Contains("ZFramework.Tooling", pluginProject, StringComparison.Ordinal);

        string packageSource = Path.Combine(plugin, "bin", "Release", "net11.0");
        string unsignedFirst = Path.Combine(temporary.Path, "orders-unsigned-1.zplugin");
        string unsignedSecond = Path.Combine(temporary.Path, "orders-unsigned-2.zplugin");
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "pack", packageSource, unsignedFirst],
            TextWriter.Null,
            error,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "pack", packageSource, unsignedSecond],
            TextWriter.Null,
            error,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            SHA256.HashData(await File.ReadAllBytesAsync(unsignedFirst, TestContext.Current.CancellationToken)),
            SHA256.HashData(await File.ReadAllBytesAsync(unsignedSecond, TestContext.Current.CancellationToken)));

        string privateKey = Path.Combine(temporary.Path, "plugin-private.pem");
        string publicKey = Path.Combine(temporary.Path, "plugin-public.pem");
        using (ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            await File.WriteAllTextAsync(
                privateKey,
                key.ExportPkcs8PrivateKeyPem(),
                TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(
                publicKey,
                key.ExportSubjectPublicKeyInfoPem(),
                TestContext.Current.CancellationToken);
        }
        string archive = Path.Combine(temporary.Path, "orders.zplugin");
        var packOutput = new StringWriter();
        int packExit = await ZCommand.RunAsync(
            [
                "plugin", "pack", packageSource, archive,
                "--signer", "test.orders", "--signing-key", privateKey
            ],
            packOutput,
            error,
            TestContext.Current.CancellationToken);
        Assert.True(packExit == 0, error.ToString());
        Assert.True(File.Exists(archive));
        Assert.Contains("generatedSourceHash", packOutput.ToString(), StringComparison.Ordinal);
        var verifyOutput = new StringWriter();
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "verify", archive, "--production", "--trusted-key", publicKey],
            verifyOutput,
            error,
            TestContext.Current.CancellationToken));
        Assert.Contains("\"valid\":true", verifyOutput.ToString(), StringComparison.Ordinal);

        string store = Path.Combine(temporary.Path, "plugin-store");
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "trust", "add", "test.orders", publicKey, "--store", store],
            TextWriter.Null,
            error,
            TestContext.Current.CancellationToken));
        var installOutput = new StringWriter();
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "install", archive, "--entry", "orders", "--store", store, "--enable"],
            installOutput,
            error,
            TestContext.Current.CancellationToken));
        Assert.Contains("\"pluginId\":\"z.plugin.orders\"", installOutput.ToString(), StringComparison.Ordinal);
        var listOutput = new StringWriter();
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "list", "--store", store],
            listOutput,
            error,
            TestContext.Current.CancellationToken));
        Assert.Contains("\"entryId\":\"orders\"", listOutput.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"Enabled\":true", listOutput.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "disable", "orders", "--store", store],
            TextWriter.Null,
            error,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "rollback", "--store", store],
            TextWriter.Null,
            error,
            TestContext.Current.CancellationToken));
        var inspectOutput = new StringWriter();
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "inspect", "orders", "--store", store],
            inspectOutput,
            error,
            TestContext.Current.CancellationToken));
        Assert.Contains("\"Enabled\":true", inspectOutput.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "doctor", "--store", store],
            TextWriter.Null,
            error,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "disable", "orders", "--store", store],
            TextWriter.Null,
            error,
            TestContext.Current.CancellationToken));
        await File.WriteAllTextAsync(
            Path.Combine(store, "profiles", "000000000003.json"),
            "{broken",
            TestContext.Current.CancellationToken);

        var hostServices = new ServiceCollection();
        hostServices.AddZFrameworkWeb(
            new SemanticVersion("0.1.0"),
            options =>
            {
                options.ApplyOptions = PluginApplyOptions.ProductionDefault;
                options.UseStore(store, production: true);
            });
        await using ServiceProvider hostProvider = hostServices.BuildServiceProvider();
        IHostedService pluginHost = hostProvider.GetServices<IHostedService>().Single();
        await pluginHost.StartAsync(TestContext.Current.CancellationToken);
        Assert.Single(hostProvider.GetRequiredService<PluginGenerationManager>().Current.Fibers);
        PluginStoreProfile recovered = await new PluginStore(store).ReadActiveProfileAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(1, recovered.Revision);
        Assert.True(Assert.Single(recovered.Entries).Enabled);
        await pluginHost.StopAsync(TestContext.Current.CancellationToken);

        string invalid = Path.Combine(plugin, "InvalidStatic.cs");
        await File.WriteAllTextAsync(
            invalid,
            "namespace Orders; public static class InvalidStatic { public static int Count; }",
            TestContext.Current.CancellationToken);
        BuildResult rejected = await RunBuildAsync(Path.Combine(plugin, "Orders.csproj"));
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.Contains("ZPL2001", rejected.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Component_command_adds_Z_once_and_business_view_remains_unprefixed()
    {
        await using var temporary = new TemporaryDirectory();
        string component = Path.Combine(temporary.Path, "ZCard.cs");
        string view = Path.Combine(temporary.Path, "CustomerCard.cs");
        Assert.Equal(0, await ZCommand.RunAsync(
            ["component", "new", "ZCard", "--output", component],
            TextWriter.Null,
            TextWriter.Null,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, await ZCommand.RunAsync(
            ["view", "new", "CustomerCard", "--output", view],
            TextWriter.Null,
            TextWriter.Null,
            TestContext.Current.CancellationToken));

        string componentSource = await File.ReadAllTextAsync(component, TestContext.Current.CancellationToken);
        string viewSource = await File.ReadAllTextAsync(view, TestContext.Current.CancellationToken);
        Assert.Contains("void ZCard", componentSource, StringComparison.Ordinal);
        Assert.DoesNotContain("ZZCard", componentSource, StringComparison.Ordinal);
        Assert.Contains("class CustomerCard", viewSource, StringComparison.Ordinal);
    }

    private static async Task<int> BuildAsync(string project)
    {
        BuildResult result = await RunBuildAsync(project);
        Assert.True(result.ExitCode == 0, result.Log);
        return result.ExitCode;
    }

    private static async Task<BuildResult> RunBuildAsync(string project)
    {
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("build");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--configuration");
        start.ArgumentList.Add("Release");
        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        string log = await stdout + await stderr;
        return new BuildResult(process.ExitCode, log);
    }

    private sealed record BuildResult(int ExitCode, string Log);

    private sealed class RecordingHandler(string response) : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"event: message\ndata: {response}\n\n",
                    System.Text.Encoding.UTF8,
                    "text/event-stream")
            };
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorHyper.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException();
    }

    private sealed class TemporaryDirectory : IAsyncDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"blazorhyper-cli-tests-{Guid.NewGuid():n}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}
