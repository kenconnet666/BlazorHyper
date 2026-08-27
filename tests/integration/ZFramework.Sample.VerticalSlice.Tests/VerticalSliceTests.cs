using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.Plugins;
using ZFramework.Sample.Approval;
using ZFramework.Sample.Auth;
using ZFramework.Sample.Contracts;
using ZFramework.Sample.Crm;
using ZFramework.Web;
using Zui.Behaviors;
using Zui.Blazor;
using Zui.Css;
using Zui.Reactivity;

namespace ZFramework.Sample.VerticalSlice.Tests;

public sealed class VerticalSliceTests
{
    [Fact]
    public async Task Packaged_sample_plugins_load_in_collectible_contexts_with_shared_framework_contracts()
    {
        WeakReference[] unloadReferences = await ActivateAndDisposePackagedPluginsAsync(
            TestContext.Current.CancellationToken);

        foreach (WeakReference reference in unloadReferences)
        {
            PluginUnloadAuditResult audit = await PluginUnloadAudit.WaitForCollectionAsync(
                reference,
                attempts: 20,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(audit.Collected, "A sample plugin AssemblyLoadContext was retained.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async ValueTask<WeakReference[]> ActivateAndDisposePackagedPluginsAsync(
        CancellationToken cancellationToken)
    {
        var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        try
        {
            PluginProfileEntry auth = Entry<AuthPlugin>("auth-alc", '1');
            PluginProfileEntry crm = Entry<CrmPlugin>("crm-alc", '2');
            PluginProfileEntry approval = Entry<ApprovalPlugin>("approval-alc", '3');
            PluginApplyResult applied = await manager.ApplyAsync(
                [auth, crm, approval],
                [
                    AssemblySource<AuthPlugin>(auth),
                    AssemblySource<CrmPlugin>(crm),
                    AssemblySource<ApprovalPlugin>(approval)
                ],
                cancellationToken: cancellationToken);
            WeakReference[] references = applied.Snapshot.Fibers.Values
                .Select(static fiber => fiber.UnloadReference!)
                .ToArray();
            Assert.All(references, static reference => Assert.True(reference.IsAlive));
            using PluginCapabilityLease<ICustomerApplication>? lease = applied.Snapshot.Acquire(
                SampleCapabilities.Customers,
                PluginLeaseKind.ApiRequest,
                "collectible-smoke");
            Assert.NotNull(lease);
            return references;
        }
        finally
        {
            await manager.DisposeAsync();
        }
    }

    [Fact]
    public async Task Auth_Crm_and_optional_Approval_form_a_reloadable_full_stack_slice()
    {
        await using var manager = new PluginGenerationManager(new SemanticVersion("0.1.0"));
        PluginProfileEntry auth = Entry<AuthPlugin>("auth", 'a');
        PluginProfileEntry crm = Entry<CrmPlugin>("crm", 'b');
        PluginProfileEntry approval = Entry<ApprovalPlugin>("approval", 'c');
        PluginApplyResult initial = await manager.ApplyAsync(
            [auth, crm, approval],
            [
                PluginCandidateSource.FromFactory(auth.EntryId, static () => new AuthPlugin()),
                PluginCandidateSource.FromFactory(crm.EntryId, static () => new CrmPlugin()),
                PluginCandidateSource.FromFactory(approval.EntryId, static () => new ApprovalPlugin())
            ],
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(3, initial.Snapshot.Fibers.Count);
        Assert.Equal(2, initial.Snapshot.Contributions
            .Get<PluginPageRegistration>(PluginPageContributions.Catalog).Count);
        Assert.Equal(2, initial.Snapshot.Contributions
            .Get<PluginNavigationItem>(PluginShellContributions.Navigation).Count);

        using PluginCapabilityLease<IIdentityContext> identity = initial.Snapshot.Acquire(
            SampleCapabilities.Identity,
            PluginLeaseKind.ApiRequest,
            "render-principal")!;
        string html = await RenderCrmAsync(manager, identity.Value.User);
        Assert.Contains("data-z-component=\"card\"", html, StringComparison.Ordinal);
        Assert.Contains(">Customers</h1>", html, StringComparison.Ordinal);
        Assert.Contains("customer-name", html, StringComparison.Ordinal);
        string forbidden = await RenderCrmAsync(manager, new ClaimsPrincipal(new ClaimsIdentity()));
        Assert.Contains("data-plugin-route-forbidden", forbidden, StringComparison.Ordinal);

        CustomerDto first;
        await using (PluginCapabilityLease<ICustomerApplication> customers =
                     initial.Snapshot.Acquire(
                         SampleCapabilities.Customers,
                         PluginLeaseKind.ApiRequest,
                         "vertical-slice")!)
        {
            first = await customers.Value.CreateAsync(
                new CreateCustomerCommand("Ada Lovelace", "ada@example.test"),
                "create-ada",
                TestContext.Current.CancellationToken);
            CustomerDto repeated = await customers.Value.CreateAsync(
                new CreateCustomerCommand("Ada Lovelace", "ada@example.test"),
                "create-ada",
                TestContext.Current.CancellationToken);
            Assert.Equal(first.Id, repeated.Id);
            Assert.Equal(first, await customers.Value.GetAsync(first.Id, TestContext.Current.CancellationToken));
            Assert.Single(await customers.Value.ListAsync(TestContext.Current.CancellationToken));
        }

        PluginOwner authOwner = initial.Snapshot.Fibers[auth.EntryId].Owner;
        PluginOwner crmOwner = initial.Snapshot.Fibers[crm.EntryId].Owner;
        PluginOwner approvalOwner = initial.Snapshot.Fibers[approval.EntryId].Owner;
        PluginProfileEntry crmV2 = Entry<CrmPlugin>("crm", 'd');
        PluginApplyResult reloaded = await manager.ApplyAsync(
            [auth, crmV2, approval],
            [
                PluginCandidateSource.FromFactory(crm.EntryId, static () => new CrmPlugin()),
                PluginCandidateSource.FromFactory(approval.EntryId, static () => new ApprovalPlugin())
            ],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(authOwner, reloaded.Snapshot.Fibers[auth.EntryId].Owner);
        Assert.NotEqual(crmOwner, reloaded.Snapshot.Fibers[crm.EntryId].Owner);
        Assert.NotEqual(approvalOwner, reloaded.Snapshot.Fibers[approval.EntryId].Owner);
        Assert.Empty(reloaded.RetirementFailures);
    }

    private static async Task<string> RenderCrmAsync(
        PluginGenerationManager manager,
        ClaimsPrincipal principal)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<CssRegistry>();
        services.AddScoped<ReactiveRuntime>();
        services.AddScoped<ICssBrowserBridge, NullCssBridge>();
        services.AddScoped<IBehaviorBrowserBridge, NullBehaviorBridge>();
        services.AddSingleton(manager);
        services.AddSingleton<IPluginAuthorizationService, ClaimsPluginAuthorizationService>();
        services.AddSingleton<AuthenticationStateProvider>(new FixedAuthenticationStateProvider(principal));
        services.AddZuiRuntime();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(
            scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        HtmlRootComponent root = await renderer.Dispatcher.InvokeAsync(
            () => renderer.RenderComponentAsync<PluginOutlet>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(PluginOutlet.Path)] = "/crm/customers"
                })));
        return await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
    }

    private static PluginProfileEntry Entry<TPlugin>(string entryId, char hashSeed)
        where TPlugin : IPlugin
    {
        Type catalog = typeof(TPlugin).Assembly.GetType(
                           GeneratedPluginManifestLoader.CatalogTypeName,
                           throwOnError: true,
                           ignoreCase: false)!;
        MethodInfo create = catalog.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
        var hash = new ContentHash(new string(hashSeed, 64));
        PluginManifest manifest = (PluginManifest)create.Invoke(null, [hash, null])!;
        return new PluginProfileEntry(new PluginEntryId(entryId), manifest, true, new JsonObject());
    }

    private static PluginCandidateSource AssemblySource<TPlugin>(PluginProfileEntry entry)
        where TPlugin : IPlugin => PluginAssemblySource.Create(
        entry.EntryId,
        typeof(TPlugin).Assembly.Location,
        entry.Manifest.EntryType);

    private sealed class FixedAuthenticationStateProvider(ClaimsPrincipal principal)
        : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(principal));
    }

    private sealed class NullCssBridge : ICssBrowserBridge
    {
        public ValueTask QueueVariablesAsync(
            string sessionId,
            string nodeId,
            CssCspMode mode,
            IReadOnlyDictionary<string, string> variables,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask InitializeAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class NullBehaviorBridge : IBehaviorBrowserBridge
    {
        public ValueTask SynchronizeAsync(
            string sessionId,
            IReadOnlyList<ZBehaviorNodeSnapshot> nodes,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask DisposeSessionAsync(
            string sessionId,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
