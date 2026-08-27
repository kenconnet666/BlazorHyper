using System.Diagnostics;
using Xunit;

namespace ZFramework.Cli.Tests;

public sealed class ScaffoldTests
{
    [Fact]
    public async Task App_and_plugin_templates_build_against_the_current_framework()
    {
        await using var temporary = new TemporaryDirectory();
        string frameworkRoot = FindRepositoryRoot();
        string app = Path.Combine(temporary.Path, "AcmeApp");
        string plugin = Path.Combine(temporary.Path, "Orders");
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(0, await ZCommand.RunAsync(
            ["new", "app", "AcmeApp", "--output", app, "--framework-root", frameworkRoot],
            output,
            error,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, await ZCommand.RunAsync(
            ["plugin", "new", "Orders", "--output", plugin, "--framework-root", frameworkRoot],
            output,
            error,
            TestContext.Current.CancellationToken));

        Assert.Equal(0, await BuildAsync(Path.Combine(app, "AcmeApp.slnx")));
        Assert.Equal(0, await BuildAsync(Path.Combine(plugin, "Orders.csproj")));
        string homeView = await File.ReadAllTextAsync(
            Path.Combine(app, "apps", "web", "Components", "Pages", "HomeView.cs"),
            TestContext.Current.CancellationToken);
        Assert.Contains("state.Count", homeView, StringComparison.Ordinal);
        Assert.DoesNotContain(".Value", homeView, StringComparison.Ordinal);
        string pluginProject = await File.ReadAllTextAsync(
            Path.Combine(plugin, "Orders.csproj"),
            TestContext.Current.CancellationToken);
        Assert.Contains("<BlazorHyperPluginGrade>LivePlugin</BlazorHyperPluginGrade>", pluginProject, StringComparison.Ordinal);
        Assert.Contains("ZFramework.Analyzers", pluginProject, StringComparison.Ordinal);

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
