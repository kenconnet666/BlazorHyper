using Xunit;

namespace Zui.Behaviors.Tests;

public sealed class BehaviorRegistryTests
{
    [Fact]
    public void Builtins_are_typed_and_custom_registration_is_owner_scoped()
    {
        var registry = new ZBehaviorRegistry();
        Assert.Equal(4, registry.Snapshot().Count);
        Assert.Equal("autoFocus", registry.Resolve(ZBuiltInBehaviors.AutoFocus.Id).ExportName);

        var custom = new ZBehavior<TestOptions>("crm.sticky-actions");
        using IDisposable lease = registry.Register(
            custom,
            "/plugins/crm/7/assets/behaviors.js",
            "stickyActions",
            "sha256:abc",
            "crm@7");
        Assert.Equal("crm@7", registry.Resolve(custom.Id).Owner);
        Assert.Throws<InvalidOperationException>(() => registry.Register(
            custom,
            "/plugins/crm/7/assets/behaviors.js",
            "stickyActions",
            "sha256:abc",
            "crm@7"));

        lease.Dispose();
        Assert.Throws<KeyNotFoundException>(() => registry.Resolve(custom.Id));
    }

    [Fact]
    public void Forget_owner_revokes_only_that_generation_and_remote_modules_are_rejected()
    {
        var registry = new ZBehaviorRegistry();
        var first = new ZBehavior<TestOptions>("crm.first");
        var second = new ZBehavior<TestOptions>("approval.second");
        using IDisposable firstLease = registry.Register(first, "./crm.js", "first", "1", "crm@1");
        using IDisposable secondLease = registry.Register(second, "./approval.js", "second", "1", "approval@1");

        Assert.Equal(1, registry.ForgetOwner("crm@1"));
        Assert.Throws<KeyNotFoundException>(() => registry.Resolve(first.Id));
        Assert.Equal("approval@1", registry.Resolve(second.Id).Owner);
        Assert.Throws<ArgumentException>(() => registry.Register(
            new ZBehavior<TestOptions>("bad.remote"),
            "https://example.invalid/behavior.js",
            "mount",
            "1",
            "bad"));
        Assert.Throws<ArgumentException>(() => registry.Register(
            new ZBehavior<TestOptions>("bad.traversal"),
            "/plugins/crm/%2e%2e/host.js",
            "mount",
            "1",
            "bad"));
    }

    [Fact]
    public void Options_are_serialized_at_the_attachment_boundary()
    {
        ZBehaviorAttachment attachment = new ZBehavior<TestOptions>("crm.test")
            .Attach(new TestOptions("ordinary C#", 3));
        Assert.Equal("ordinary C#", attachment.Options.GetProperty("name").GetString());
        Assert.Equal(3, attachment.Options.GetProperty("count").GetInt32());
    }

    private sealed record TestOptions(string Name, int Count);
}
