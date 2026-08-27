using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.DevReflection;
using ZFramework.DevTools;
using ZFramework.Observability;
using ZFramework.Plugins;
using ZFramework.Web;
using Zui.Blazor;

namespace ZFramework.Mcp.Tests;

public sealed class McpRegistrationTests
{
    [Fact]
    public async Task Runtime_diagnostics_publish_system_observations_and_actions()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddZFrameworkWeb(new SemanticVersion("0.1.0"));
        builder.Services.AddZuiRuntime();
        builder.Services.AddBlazorHyperRuntimeDiagnostics();
        IHost host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            ControlPlaneCatalogService catalog =
                host.Services.GetRequiredService<ControlPlaneCatalogService>();
            Assert.Equal(3, catalog.GetObservationCatalog().Count);
            Assert.Single(catalog.GetActionCatalog());

            ObservationEnvelope runtime = await host.Services
                .GetRequiredService<ObservationService>()
                .ReadAsync(
                    new ControlPlaneId("system.runtime"),
                    null,
                    new ControlPlaneCaller("test", new HashSet<string> { "read" }, true),
                    TestContext.Current.CancellationToken);
            Assert.Equal("Active", runtime.Data!["hostStatus"]!.GetValue<string>());

            ActionResult flushed = await host.Services
                .GetRequiredService<ActionService>()
                .InvokeAsync(
                    new ControlPlaneId("system.reactive.flush"),
                    null,
                    new ControlPlaneCaller("test", new HashSet<string> { "write" }, true),
                    new ActionInvocationOptions(DryRun: true),
                    TestContext.Current.CancellationToken);
            Assert.True(flushed.Data!["dryRun"]!.GetValue<bool>());
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
            await ((IAsyncDisposable)host).DisposeAsync();
        }
    }

    [Fact]
    public void Http_transport_is_development_gated_and_reflection_is_conditionally_registered()
    {
        var production = new TestEnvironment(Environments.Production);
        Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddBlazorHyperMcpHttp(production));

        var development = new TestEnvironment(Environments.Development);
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new PluginGenerationManager(new SemanticVersion("0.1.0")));
        builder.Services.AddBlazorHyperMcpHttp(
            development,
            reflection: new DevReflectionOptions(
                DevReflectionMode.Invoke,
                DevReflectionApprovalPolicy.TrustedLocal,
                true,
                true,
                TimeSpan.FromMinutes(1),
                TimeSpan.FromSeconds(1),
                4096));
        using IHost host = builder.Build();

        Assert.NotNull(host.Services.GetService<DevReflectionService>());
        Assert.NotNull(host.Services.GetService<McpControlPlaneOptions>());
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "ZFramework.Mcp.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
