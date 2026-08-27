using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Web.DevServer.Tests;

public sealed class DevelopmentCoordinatorTests
{
    [Fact]
    public async Task Development_services_register_one_coordinator_and_hosted_watcher()
    {
        PluginProfileEntry template = CreateEntry();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddZFrameworkWeb(new SemanticVersion("0.1.0"));
        services.AddZFrameworkDevelopment(options => options.Add(
            new PluginDevelopmentDescriptor(
                template,
                Path.Combine(Environment.CurrentDirectory, "fixture.csproj"),
                "fixture.dll",
                "Fixture.Plugin",
                [])));

        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<PluginDevelopmentCoordinator>());
        Assert.IsType<DotNetPluginBuildRunner>(
            provider.GetRequiredService<IPluginBuildRunner>());
        Assert.Contains(
            provider.GetServices<IHostedService>(),
            static service => service is PluginSourceWatcher);
    }

    [Theory]
    [InlineData("Page.cs", true, false, ReloadLevel.PluginGenerationSwap)]
    [InlineData("Page.cs", false, true, ReloadLevel.MetadataUpdate)]
    [InlineData("Plugin.csproj", true, false, ReloadLevel.PluginGenerationSwap)]
    [InlineData("Directory.Build.props", false, true, ReloadLevel.HostGenerationRestart)]
    [InlineData("Migrations/001.cs", true, false, ReloadLevel.MigrationGate)]
    public void Classifier_selects_the_minimum_safe_reload_level(
        string path,
        bool livePlugin,
        bool host,
        ReloadLevel expected)
    {
        Assert.Equal(expected, ReloadClassifier.Classify(path, livePlugin, host).Level);
    }

    [Fact]
    public async Task Failed_build_never_changes_active_generation_and_next_success_recovers()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        PluginProfileEntry template = CreateEntry();
        var runner = new FakeBuildRunner();
        var coordinator = new PluginDevelopmentCoordinator(
            manager,
            runner,
            Path.Combine(Path.GetTempPath(), "blazorhyper-devserver-tests"),
            [
                new PluginDevelopmentDescriptor(
                    template,
                    Path.Combine(Environment.CurrentDirectory, "fixture.csproj"),
                    "fixture.dll",
                    "Fixture.Plugin",
                    [])
            ]);

        DevelopmentReloadEvent initial = await coordinator.InitializeAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(DevelopmentReloadStatus.Applied, initial.Status);
        Assert.Equal(1, manager.Current.Revision);

        runner.FailNext = true;
        DevelopmentReloadEvent rejected = await coordinator.ReloadAsync(
            [template.EntryId],
            TestContext.Current.CancellationToken);
        Assert.Equal(DevelopmentReloadStatus.Rejected, rejected.Status);
        Assert.Equal(1, manager.Current.Revision);

        DevelopmentReloadEvent recovered = await coordinator.ReloadAsync(
            [template.EntryId],
            TestContext.Current.CancellationToken);
        Assert.Equal(DevelopmentReloadStatus.Applied, recovered.Status);
        Assert.Equal(2, manager.Current.Revision);
        Assert.Equal(3, runner.BuildCount);
        Assert.Equal(3, coordinator.Snapshot().RecentEvents.Count);
    }

    private static PluginProfileEntry CreateEntry() => new(
        new PluginEntryId("fixture"),
        new PluginManifest(
            new PluginId("z.test.fixture"),
            new SemanticVersion("1.0.0"),
            new SemanticVersionRange("[0.1.0,0.2.0)"),
            "fixture.dll",
            "Fixture.Plugin",
            PluginGrade.LivePlugin,
            [],
            [],
            [],
            new ContentHash(new string('0', 64))),
        true,
        new JsonObject());

    private sealed class FakeBuildRunner : IPluginBuildRunner
    {
        public int BuildCount { get; private set; }
        public bool FailNext { get; set; }

        public ValueTask<PluginBuildResult> BuildAsync(
            PluginDevelopmentDescriptor descriptor,
            PluginGeneration generation,
            string stagingRoot,
            CancellationToken cancellationToken = default)
        {
            BuildCount++;
            if (FailNext)
            {
                FailNext = false;
                return ValueTask.FromResult(
                    new PluginBuildResult(
                        descriptor.Template.EntryId,
                        false,
                        "failed-stage",
                        null,
                        null,
                        TimeSpan.FromMilliseconds(1),
                        "compiler error",
                        "compile failed"));
            }

            char seed = "0123456789abcdef"[BuildCount % 16];
            PluginProfileEntry profile = descriptor.Template with
            {
                Manifest = descriptor.Template.Manifest with
                {
                    ContentHash = new ContentHash(new string(seed, 64))
                }
            };
            return ValueTask.FromResult(
                new PluginBuildResult(
                    profile.EntryId,
                    true,
                    $"stage-{BuildCount}",
                    profile,
                    PluginCandidateSource.FromFactory(profile.EntryId, static () => new EmptyPlugin()),
                    TimeSpan.FromMilliseconds(1),
                    "ok",
                    null));
        }
    }

    private sealed class EmptyPlugin : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }
}
