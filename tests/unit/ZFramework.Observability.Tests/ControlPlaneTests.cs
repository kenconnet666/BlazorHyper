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
    public async Task System_registrations_share_catalog_policy_budget_audit_and_timeline()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        var system = new SystemControlPlaneRegistry();
        using IDisposable observation = system.RegisterObservation(
            new ObservationRegistration(
                new ObservationDescriptor(
                    new ControlPlaneId("system.test.summary"),
                    "System summary",
                    "1",
                    DataClassification.Confidential,
                    TimeSpan.FromSeconds(2),
                    16 * 1024,
                    "read"),
                static (_, context) =>
                {
                    Assert.Null(context.Owner);
                    return ValueTask.FromResult<JsonNode?>(new JsonObject
                    {
                        ["status"] = "healthy",
                        ["password"] = "hidden"
                    });
                }));
        int counter = 0;
        using IDisposable action = system.RegisterAction(
            new ActionRegistration(
                new ActionDescriptor(
                    new ControlPlaneId("system.test.increment"),
                    "Increment",
                    "1",
                    ActionRisk.Stateful,
                    new HashSet<string> { "write" },
                    RequiresApproval: true,
                    SupportsDryRun: true,
                    TimeSpan.FromSeconds(2),
                    "test"),
                (request, context) =>
                {
                    Assert.Null(context.Owner);
                    if (!context.DryRun) counter += request?.GetValue<int>() ?? 0;
                    return ValueTask.FromResult<JsonNode?>(JsonValue.Create(counter));
                }));
        var timeline = new TimelineStore();
        var audit = new AuditStore();
        var observations = new ObservationService(manager, timeline, system);
        var actions = new ActionService(manager, timeline, audit, system);
        var catalog = new ControlPlaneCatalogService(manager, system);

        ObservationEnvelope observed = await observations.ReadAsync(
            new ControlPlaneId("system.test.summary"),
            null,
            new ControlPlaneCaller("tester", new HashSet<string> { "read" }, true),
            TestContext.Current.CancellationToken);
        ActionResult invoked = await actions.InvokeAsync(
            new ControlPlaneId("system.test.increment"),
            JsonValue.Create(3),
            new ControlPlaneCaller("tester", new HashSet<string> { "write" }, true),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("[REDACTED]", observed.Data!["password"]!.GetValue<string>());
        Assert.Equal(3, invoked.Data!.GetValue<int>());
        Assert.Null(invoked.Owner);
        Assert.Null(Assert.Single(catalog.GetObservationCatalog()).Owner);
        Assert.Null(Assert.Single(catalog.GetActionCatalog()).Owner);
        Assert.Equal(4, timeline.Query().Count);
        Assert.Single(audit.Snapshot());
    }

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
    public async Task Observation_and_action_enforce_request_and_response_budgets()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        var system = new SystemControlPlaneRegistry();
        using IDisposable observation = system.RegisterObservation(
            new ObservationRegistration(
                new ObservationDescriptor(
                    new ControlPlaneId("system.test.budgeted-observation"),
                    "Budgeted observation",
                    "1",
                    DataClassification.Internal,
                    TimeSpan.FromSeconds(1),
                    MaximumResponseBytes: 1024,
                    RequiredScope: "read",
                    MaximumRequestBytes: 16),
                static (_, _) => ValueTask.FromResult<JsonNode?>(new JsonObject())));
        using IDisposable action = system.RegisterAction(
            new ActionRegistration(
                new ActionDescriptor(
                    new ControlPlaneId("system.test.budgeted-action"),
                    "Budgeted action",
                    "1",
                    ActionRisk.ReadOnly,
                    new HashSet<string> { "read" },
                    RequiresApproval: false,
                    SupportsDryRun: false,
                    TimeSpan.FromSeconds(1),
                    "test",
                    MaximumRequestBytes: 16,
                    MaximumResponseBytes: 64),
                static (_, _) => ValueTask.FromResult<JsonNode?>(
                    JsonValue.Create(new string('x', 1024)))));
        var caller = new ControlPlaneCaller("tester", new HashSet<string> { "read" }, true);

        var observations = new ObservationService(manager, new TimelineStore(), system);
        await Assert.ThrowsAsync<ArgumentException>(() => observations.ReadAsync(
                new ControlPlaneId("system.test.budgeted-observation"),
                JsonValue.Create(new string('x', 100)),
                caller,
                TestContext.Current.CancellationToken)
            .AsTask());

        var actions = new ActionService(manager, new TimelineStore(), new AuditStore(), system);
        ActionResult result = await actions.InvokeAsync(
            new ControlPlaneId("system.test.budgeted-action"),
            null,
            caller,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Truncated);
        Assert.True(result.Data!["truncated"]!.GetValue<bool>());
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
