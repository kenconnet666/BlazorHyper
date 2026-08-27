using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.Plugins;

namespace ZFramework.Observability.Tests;

public sealed class ControlPlaneTests
{
    [Fact]
    public async Task Observation_uses_one_snapshot_redacts_secrets_and_holds_owner_lease()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        PluginProfileEntry entry = Entry("diagnostics", "1.0.0");
        await manager.ApplyAsync(
            [entry],
            [PluginCandidateSource.FromFactory(entry.EntryId, static () => new DiagnosticPlugin())],
            cancellationToken: TestContext.Current.CancellationToken);
        var timeline = new TimelineStore();
        var service = new ObservationService(manager, timeline);

        ObservationEnvelope result = await service.ReadAsync(
            new ControlPlaneId("z.test.summary"),
            JsonValue.Create(41),
            new ControlPlaneCaller("tester", new HashSet<string> { "read" }, true),
            TestContext.Current.CancellationToken);

        Assert.Equal(42, result.Data!["answer"]!.GetValue<int>());
        Assert.Equal("[REDACTED]", result.Data["password"]!.GetValue<string>());
        Assert.Equal(1, result.Redaction.FieldsRemoved);
        Assert.Equal(1, result.HostGeneration);
        Assert.Equal(2, timeline.Query(correlationId: result.CorrelationId).Count);
        Assert.Empty(manager.Current.Fibers[entry.EntryId].Leases.Snapshot().Active);
    }

    [Fact]
    public async Task Action_enforces_scope_approval_dry_run_idempotency_and_audit()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        PluginProfileEntry entry = Entry("actions", "1.0.0");
        var plugin = new DiagnosticPlugin();
        await manager.ApplyAsync(
            [entry],
            [PluginCandidateSource.FromFactory(entry.EntryId, () => plugin)],
            cancellationToken: TestContext.Current.CancellationToken);
        var timeline = new TimelineStore();
        var audit = new AuditStore();
        var actions = new ActionService(manager, timeline, audit);

        await Assert.ThrowsAsync<ActionApprovalRequiredException>(
            () => actions.InvokeAsync(
                    new ControlPlaneId("z.test.increment"),
                    JsonValue.Create(2),
                    new ControlPlaneCaller("tester", new HashSet<string> { "write" }, false),
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());

        var caller = new ControlPlaneCaller("tester", new HashSet<string> { "write" }, true);
        ActionResult first = await actions.InvokeAsync(
            new ControlPlaneId("z.test.increment"),
            JsonValue.Create(2),
            caller,
            new ActionInvocationOptions(IdempotencyKey: "same"),
            TestContext.Current.CancellationToken);
        ActionResult repeated = await actions.InvokeAsync(
            new ControlPlaneId("z.test.increment"),
            JsonValue.Create(2),
            caller,
            new ActionInvocationOptions(IdempotencyKey: "same"),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, first.Data!.GetValue<int>());
        Assert.True(repeated.FromIdempotencyCache);
        Assert.Equal(2, plugin.Counter);
        Assert.Equal(2, audit.Snapshot().Count);
        Assert.Contains(audit.Snapshot(), static entry => !entry.Succeeded);
    }

    [Fact]
    public async Task Plugin_removal_atomically_removes_control_plane_catalog_entries()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        PluginProfileEntry entry = Entry("remove", "1.0.0");
        await manager.ApplyAsync(
            [entry],
            [PluginCandidateSource.FromFactory(entry.EntryId, static () => new DiagnosticPlugin())],
            cancellationToken: TestContext.Current.CancellationToken);
        var service = new ObservationService(manager, new TimelineStore());

        await manager.ApplyAsync([], [], cancellationToken: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => service.ReadAsync(
                    new ControlPlaneId("z.test.summary"),
                    JsonValue.Create(1),
                    new ControlPlaneCaller("tester", new HashSet<string> { "read" }, true),
                    TestContext.Current.CancellationToken)
                .AsTask());
    }

    private static PluginProfileEntry Entry(string id, string version) => new(
        new PluginEntryId(id),
        new PluginManifest(
            new PluginId($"z.test.{id}"),
            new SemanticVersion(version),
            new SemanticVersionRange("[0.1.0,0.2.0)"),
            $"{id}.dll",
            $"Tests.{id}.Plugin",
            PluginGrade.LivePlugin,
            [],
            [],
            [],
            new ContentHash(
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}:{version}")))
                    .ToLowerInvariant())),
        true,
        new JsonObject());

    private sealed class DiagnosticPlugin : IPlugin
    {
        public int Counter { get; private set; }

        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
        {
            context.AddObservation<int, JsonObject>(
                new ObservationDescriptor(
                    new ControlPlaneId("z.test.summary"),
                    "Summary",
                    "1",
                    DataClassification.Confidential,
                    TimeSpan.FromSeconds(2),
                    16 * 1024,
                    "read"),
                static (value, _) => ValueTask.FromResult(
                    new JsonObject
                    {
                        ["answer"] = value + 1,
                        ["password"] = "never-return-this"
                    }));
            context.AddAction<int, int>(
                new ActionDescriptor(
                    new ControlPlaneId("z.test.increment"),
                    "Increment",
                    "1",
                    ActionRisk.Stateful,
                    new HashSet<string> { "write" },
                    RequiresApproval: true,
                    SupportsDryRun: true,
                    TimeSpan.FromSeconds(2),
                    "test"),
                (amount, invocation) =>
                {
                    if (!invocation.DryRun)
                    {
                        Counter += amount;
                    }

                    return ValueTask.FromResult(Counter);
                });
            return ValueTask.CompletedTask;
        }
    }
}
