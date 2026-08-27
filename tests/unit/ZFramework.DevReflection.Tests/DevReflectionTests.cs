using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.Observability;
using ZFramework.Plugins;

namespace ZFramework.DevReflection.Tests;

public sealed class DevReflectionTests
{
    private static readonly ReflectionMemberFlags All =
        ReflectionMemberFlags.Public |
        ReflectionMemberFlags.NonPublic |
        ReflectionMemberFlags.Instance |
        ReflectionMemberFlags.Static;

    [Fact]
    public async Task Invoke_mode_supports_private_instance_generic_async_ref_out_and_members()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        var options = new DevReflectionOptions(
            DevReflectionMode.Invoke,
            DevReflectionApprovalPolicy.TrustedLocal,
            IsDevelopment: true,
            IsLoopbackOrStdio: true,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(2),
            64 * 1024);
        using var handles = new DevObjectHandleRegistry(manager, options);
        var service = new DevReflectionService(options, handles, new TimelineStore(), new AuditStore());
        AssemblyIdentity assembly = Identity(typeof(ReflectionTarget));
        var type = new ReflectionTypeLocator(
            assembly.Name,
            assembly.Mvid,
            typeof(ReflectionTarget).FullName!,
            null,
            null);
        DevObjectHandle instance = service.CreateInstance(
            new ReflectionConstructorLocator(
                type.AssemblyName,
                type.ModuleVersionId,
                type.TypeName,
                [typeof(int).FullName!],
                All,
                null,
                null),
            [JsonValue.Create(5)],
            approved: true);

        Assert.Equal(5, service.GetProperty(instance.Id, "Value", All, true)!.GetValue<int>());
        service.SetProperty(instance.Id, "Value", JsonValue.Create(7), All, true);
        service.SetField(instance.Id, "_hidden", JsonValue.Create(11), All, true);
        Assert.Equal(11, service.GetField(instance.Id, "_hidden", All, true)!.GetValue<int>());

        ReflectionInvocationResult mutation = await service.InvokeAsync(
            new ReflectionMethodLocator(
                assembly.Name,
                assembly.Mvid,
                typeof(ReflectionTarget).FullName!,
                "Mutate",
                [],
                [typeof(int).FullName!, typeof(int).FullName!, typeof(string).FullName!],
                All,
                null,
                null),
            instance.Id,
            [JsonValue.Create(3), JsonValue.Create(4)],
            approved: true,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(10, mutation.Value!.GetValue<int>());
        Assert.Equal(8, mutation.RefOut["doubled"]!.GetValue<int>());
        Assert.Equal("ok", mutation.RefOut["label"]!.GetValue<string>());

        ReflectionInvocationResult generic = await service.InvokeAsync(
            new ReflectionMethodLocator(
                assembly.Name,
                assembly.Mvid,
                typeof(ReflectionTarget).FullName!,
                "EchoAsync",
                [typeof(int).AssemblyQualifiedName!],
                ["T"],
                All,
                null,
                null),
            instance.Id,
            [JsonValue.Create(99)],
            approved: true,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(99, generic.Value!.GetValue<int>());

        service.SetStaticField(type, "StaticField", JsonValue.Create(13), All, true);
        service.SetStaticProperty(type, "StaticProperty", JsonValue.Create(17), All, true);
        Assert.Equal(13, service.GetStaticField(type, "StaticField", All, true)!.GetValue<int>());
        Assert.Equal(17, service.GetStaticProperty(type, "StaticProperty", All, true)!.GetValue<int>());
    }

    [Fact]
    public async Task Generation_scoped_handles_are_invalidated_on_snapshot_change()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        var options = new DevReflectionOptions(
            DevReflectionMode.Invoke,
            DevReflectionApprovalPolicy.TrustedLocal,
            true,
            true,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(1),
            1024);
        using var handles = new DevObjectHandleRegistry(manager, options);
        var owner = new PluginOwner(
            new PluginEntryId("stale"),
            new PluginGeneration(1),
            FiberId.New());
        DevObjectHandle handle = handles.Add(new object(), owner);

        PluginProfileEntry entry = Entry("other");
        await manager.ApplyAsync(
            [entry],
            [PluginCandidateSource.FromFactory(entry.EntryId, static () => new EmptyPlugin())],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, handles.Count);
        Assert.Throws<KeyNotFoundException>(() => handles.Get(handle.Id));
    }

    [Fact]
    public void Production_and_remote_invoke_profiles_fail_fast()
    {
        Assert.Throws<InvalidOperationException>(() => new DevReflectionOptions(
            DevReflectionMode.Invoke,
            DevReflectionApprovalPolicy.TrustedLocal,
            IsDevelopment: false,
            IsLoopbackOrStdio: true,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(1),
            1024).Validate());
        Assert.Throws<InvalidOperationException>(() => new DevReflectionOptions(
            DevReflectionMode.Invoke,
            DevReflectionApprovalPolicy.TrustedLocal,
            IsDevelopment: true,
            IsLoopbackOrStdio: false,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(1),
            1024).Validate());
    }

    private static AssemblyIdentity Identity(Type type) => new(
        type.Assembly.GetName().Name!,
        type.Assembly.ManifestModule.ModuleVersionId);

    private static PluginProfileEntry Entry(string id) => new(
        new PluginEntryId(id),
        new PluginManifest(
            new PluginId($"z.test.{id}"),
            new SemanticVersion("1.0.0"),
            new SemanticVersionRange("[0.1.0,0.2.0)"),
            $"{id}.dll",
            $"Tests.{id}.Plugin",
            PluginGrade.LivePlugin,
            [], [], [],
            new ContentHash(Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant())),
        true,
        new JsonObject());

    private sealed record AssemblyIdentity(string Name, Guid Mvid);

    private sealed class EmptyPlugin : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private sealed class ReflectionTarget
    {
        private int _hidden = 0;

        public ReflectionTarget(int value)
        {
            Value = value;
        }

        public int Value { get; set; }
        public static int StaticField = 0;
        public static int StaticProperty { get; set; }

        private int Mutate(int add, ref int doubled, out string label)
        {
            doubled *= 2;
            label = "ok";
            return Value + add + (_hidden - _hidden);
        }

        private static async ValueTask<T> EchoAsync<T>(T value)
        {
            await Task.Yield();
            return value;
        }
    }
}
