using ZFramework.Abstractions;

namespace ZFramework.TestPlugin.Contracts;

public interface ITestPluginService
{
    string Version { get; }
}

public static class TestPluginCapabilities
{
    public static Capability<ITestPluginService> Service { get; } =
        new(new CapabilityId("z.test.fixture-service"));
}
