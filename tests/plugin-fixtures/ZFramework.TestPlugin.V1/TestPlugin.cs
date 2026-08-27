using ZFramework.Abstractions;
using ZFramework.TestPlugin.Contracts;

namespace ZFramework.TestPlugin;

public sealed class TestPlugin : IPlugin
{
    public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        context.Provide(TestPluginCapabilities.Service, new TestPluginService("v1"));
        return ValueTask.CompletedTask;
    }

    private sealed record TestPluginService(string Version) : ITestPluginService;
}
