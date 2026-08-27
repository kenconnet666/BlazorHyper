using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.DevReflection;
using ZFramework.Plugins;

namespace ZFramework.Mcp.Tests;

public sealed class McpRegistrationTests
{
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
