using System.Security.Cryptography;
using System.Text;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using ZFramework.Abstractions;
using ZFramework.Plugins;
using Zui.Blazor;
using Zui.Behaviors;
using Zui.Css;
using Zui.Reactivity;

namespace ZFramework.Web.Tests;

public sealed class PluginWebTests
{
    private static readonly SemanticVersion HostApi = new("0.1.0");

    [Fact]
    public async Task Production_security_headers_and_runtime_css_share_one_nonce()
    {
        var environment = new TestEnvironment(Environments.Production);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddZuiRuntime();
        services.AddBlazorHyperWebSecurity();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        var application = new ApplicationBuilder(provider);
        string? nonce = null;
        application.UseBlazorHyperSecurityHeaders(environment);
        application.Run(async context =>
        {
            await using AsyncServiceScope reroutedScope = provider.CreateAsyncScope();
            context.RequestServices = reroutedScope.ServiceProvider;
            ZuiRenderOptions options = context.RequestServices
                .GetRequiredService<IZuiRenderOptionsProvider>()
                .GetOptions();
            Assert.Equal(CssCspMode.Strict, options.Css.CspMode);
            Assert.NotNull(options.StyleNonce);
            nonce = options.StyleNonce;
            await context.Response.WriteAsync("ok");
        });
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        provider.GetRequiredService<IHttpContextAccessor>().HttpContext = http;

        await application.Build()(http);
        provider.GetRequiredService<IHttpContextAccessor>().HttpContext = null;

        Assert.Contains(
            $"'nonce-{nonce}'",
            http.Response.Headers.ContentSecurityPolicy.ToString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "connect-src 'self'",
            http.Response.Headers.ContentSecurityPolicy.ToString(),
            StringComparison.Ordinal);
        Assert.Equal("nosniff", http.Response.Headers.XContentTypeOptions);
        Assert.Equal("DENY", http.Response.Headers.XFrameOptions);
        Assert.Equal("no-referrer", http.Response.Headers["Referrer-Policy"]);
    }

    [Fact]
    public async Task Hosted_plugin_profile_activates_and_drains_the_runtime()
    {
        PluginProfileEntry entry = Entry("hosted", "1.0.0");
        var services = new ServiceCollection();
        services.AddZFrameworkWeb(
            HostApi,
            options => options.Add(
                entry,
                Source(entry, () => new PagePlugin("hosted-page", "/hosted", "Hosted"))));
        await using ServiceProvider provider = services.BuildServiceProvider();
        IHostedService hosted = provider.GetServices<IHostedService>().Single();

        await hosted.StartAsync(TestContext.Current.CancellationToken);

        PluginGenerationManager manager = provider.GetRequiredService<PluginGenerationManager>();
        Assert.Single(manager.Current.Fibers);
        Assert.Equal(PluginHostStatus.Active, provider.GetRequiredService<PluginHostState>().Snapshot().Status);
        Assert.NotNull(PluginRouteTable.Build(manager.Current).Match("/hosted"));

        await hosted.StopAsync(TestContext.Current.CancellationToken);

        Assert.Single(manager.Current.Fibers);
        Assert.Equal(PluginHostStatus.Stopped, provider.GetRequiredService<PluginHostState>().Snapshot().Status);

        await manager.DisposeAsync();
        Assert.Empty(manager.Current.Fibers);
    }

    [Fact]
    public void Typed_route_pattern_matches_builds_and_rejects_ambiguous_shapes()
    {
        var pattern = new PluginRoutePattern("/crm/customers/{customerId}/{*rest}");
        Assert.True(pattern.TryMatch(
            "/crm/customers/42/orders/open",
            out IReadOnlyDictionary<string, string>? values));
        Assert.Equal("42", values["customerId"]);
        Assert.Equal("orders/open", values["rest"]);
        Assert.Equal(
            "/crm/customers/42/orders/open",
            pattern.Build(
                new Dictionary<string, object?>
                {
                    ["customerId"] = 42,
                    ["rest"] = "orders/open"
                }));

        Assert.Throws<ArgumentException>(() => new PluginRoutePattern("/crm/{*rest}/invalid"));
    }

    [Fact]
    public async Task Contribution_snapshot_replaces_affected_pages_and_preserves_independent_pages()
    {
        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry crmV1 = Entry("crm", "1.0.0");
        PluginProfileEntry independent = Entry("help", "1.0.0");
        PluginApplyResult first = await manager.ApplyAsync(
            [crmV1, independent],
            [
                Source(crmV1, () => new PagePlugin("crm-page", "/crm", "CRM v1")),
                Source(independent, () => new PagePlugin("help-page", "/help", "Help"))
            ],
            cancellationToken: TestContext.Current.CancellationToken);
        PluginOwner helpOwner = PluginRouteTable.Build(first.Snapshot)
            .Match("/help")!.Registration.Owner;

        PluginProfileEntry crmV2 = Entry("crm", "2.0.0");
        PluginApplyResult second = await manager.ApplyAsync(
            [crmV2, independent],
            [Source(crmV2, () => new PagePlugin("crm-page", "/crm", "CRM v2"))],
            cancellationToken: TestContext.Current.CancellationToken);
        PluginRouteTable routes = PluginRouteTable.Build(second.Snapshot);

        PluginRouteMatch crm = routes.Match("/crm")!;
        Assert.Equal(new PluginGeneration(2), crm.Registration.Owner.Generation);
        Assert.Equal(helpOwner, routes.Match("/help")!.Registration.Owner);
        Assert.Equal(
            2,
            second.Snapshot.Contributions
                .Get<PluginPageRegistration>(PluginPageContributions.Catalog)
                .Count);
    }

    [Fact]
    public async Task Stable_plugin_outlet_renders_a_live_plugin_page_during_ssr()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<CssRegistry>();
        services.AddScoped<ReactiveRuntime>(_ => new ReactiveRuntime(new ManualDispatcher()));
        services.AddScoped<ICssBrowserBridge, NullBrowserBridge>();
        services.AddScoped<IBehaviorBrowserBridge, NullBehaviorBridge>();
        services.AddSingleton<IPluginAuthorizationService, ClaimsPluginAuthorizationService>();
        services.AddZuiRuntime();
        services.AddSingleton(new PluginGenerationManager(HostApi));
        await using ServiceProvider provider = services.BuildServiceProvider();
        PluginGenerationManager manager = provider.GetRequiredService<PluginGenerationManager>();
        PluginProfileEntry crm = Entry("crm", "1.0.0");
        await manager.ApplyAsync(
            [crm],
            [Source(crm, () => new PagePlugin("crm-page", "/crm/{id}", "Customer"))],
            cancellationToken: TestContext.Current.CancellationToken);

        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IServiceProvider scoped = scope.ServiceProvider;
        await using var renderer = new HtmlRenderer(
            scoped,
            scoped.GetRequiredService<ILoggerFactory>());
        HtmlRootComponent root = await renderer.Dispatcher.InvokeAsync(
            () => renderer.RenderComponentAsync<PluginOutlet>(
                ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(PluginOutlet.Path)] = "/crm/42"
                    })));
        string html = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);

        Assert.Contains(">Customer</h1>", html, StringComparison.Ordinal);
        Assert.Contains(">42</span>", html, StringComparison.Ordinal);
        Assert.Single(manager.Current.Fibers[crm.EntryId].Leases.Snapshot().Active);
    }

    [Fact]
    public async Task Page_loaders_actions_and_permission_filtered_navigation_are_typed()
    {
        PluginOwner owner = new(
            new PluginEntryId("crm"),
            new PluginGeneration(1),
            FiberId.New());
        var page = new PageContext(
            owner,
            new PluginRouteId("crm.customer"),
            new Dictionary<string, string> { ["id"] = "42" },
            7,
            TestContext.Current.CancellationToken);
        PageLoader<string> loader = PageLoader<string>.Create(context =>
            ValueTask.FromResult(PageLoadResult<string>.Loaded(
                "customer-" + context.Page.RouteValues["id"],
                "etag-42")));
        PageLoadResult<string> loaded = await loader.LoadAsync(
            new PageLoadContext(page, new Dictionary<string, IReadOnlyList<string>>(),
                new Dictionary<string, string>(), TestContext.Current.CancellationToken));
        Assert.Equal(PageLoadStatus.Loaded, loaded.Status);
        Assert.Equal("customer-42", loaded.Data);
        Assert.Equal("etag-42", loaded.ETag);
        Assert.Throws<ArgumentException>(() => PageLoadResult<string>.Redirect("https://example.invalid"));

        PageAction<string, int> action = PageAction<string, int>.Create((command, _) =>
            ValueTask.FromResult(string.IsNullOrWhiteSpace(command)
                ? PageActionResult<int>.ValidationFailed(
                    [new PageValidationError("name", "required", "Name is required.")])
                : PageActionResult<int>.Succeeded(command.Length)));
        PageActionResult<int> invalid = await action.ExecuteAsync(
            string.Empty,
            new PageActionContext(page, "test", "idem-1", TestContext.Current.CancellationToken));
        Assert.Equal(PageActionStatus.ValidationFailed, invalid.Status);
        Assert.Equal("name", Assert.Single(invalid.ValidationErrors).Field);
        Assert.Equal(
            3,
            (await action.ExecuteAsync(
                "Ada",
                new PageActionContext(page, "test", "idem-2", TestContext.Current.CancellationToken))).Value);

        var authorization = new ClaimsPluginAuthorizationService();
        var required = new HashSet<PermissionId> { new("crm.read") };
        var granted = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("permission", "crm.read")],
            authenticationType: "test"));
        Assert.True(await authorization.AuthorizeAsync(
            granted,
            required,
            TestContext.Current.CancellationToken));
        Assert.False(await authorization.AuthorizeAsync(
            new ClaimsPrincipal(new ClaimsIdentity()),
            required,
            TestContext.Current.CancellationToken));

        await using var manager = new PluginGenerationManager(HostApi);
        PluginProfileEntry shell = Entry("shell", "1.0.0");
        await manager.ApplyAsync(
            [shell],
            [Source(shell, static () => new ShellPlugin())],
            cancellationToken: TestContext.Current.CancellationToken);
        IReadOnlyList<PluginContribution<PluginNavigationItem>> anonymous =
            await PluginShellContributions.VisibleNavigationAsync(
                manager.Current,
                new ClaimsPrincipal(new ClaimsIdentity()),
                authorization,
                TestContext.Current.CancellationToken);
        IReadOnlyList<PluginContribution<PluginNavigationItem>> visible =
            await PluginShellContributions.VisibleNavigationAsync(
                manager.Current,
                granted,
                authorization,
                TestContext.Current.CancellationToken);
        Assert.Empty(anonymous);
        Assert.Equal("Customers", Assert.Single(visible).Value.Label);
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
                Convert.ToHexString(
                        SHA256.HashData(Encoding.UTF8.GetBytes($"{id}:{version}")))
                    .ToLowerInvariant())),
        true,
        []);

    private static PluginCandidateSource Source(
        PluginProfileEntry entry,
        Func<IPlugin> factory) =>
        PluginCandidateSource.FromFactory(entry.EntryId, factory);

    private sealed class PagePlugin(
        string routeId,
        string pattern,
        string title) : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
        {
            context.AddPage(
                new PluginPageDescriptor(
                    new PluginRouteId(routeId),
                    new PluginRoutePattern(pattern),
                    title),
                () => new TestPage(title));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestPage(string title) : PluginPage
    {
        private string _id = string.Empty;

        public override ValueTask SetupAsync(PageContext context)
        {
            _id = context.RouteValues.GetValueOrDefault("id", string.Empty);
            return ValueTask.CompletedTask;
        }

        public override void Compose(Ui ui)
        {
            ui.H1(title);
            ui.SPAN(_id);
        }
    }

    private sealed class ShellPlugin : IPlugin
    {
        public ValueTask ConfigureAsync(IPluginContext context, CancellationToken cancellationToken)
        {
            var permission = new PermissionId("crm.read");
            context.AddPermission(new PermissionDescriptor(permission, "Read CRM"));
            context.AddNavigation(new PluginNavigationItem(
                new ContributionId("crm.customers"),
                "Customers",
                "/crm/customers",
                10,
                new HashSet<PermissionId> { permission }));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "ZFramework.Web.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class ManualDispatcher : IReactiveDispatcher
    {
        public void Post(Func<ValueTask> work)
        {
        }
    }

    private sealed class NullBrowserBridge : ICssBrowserBridge
    {
        public ValueTask QueueVariablesAsync(
            string sessionId,
            string nodeId,
            CssCspMode mode,
            IReadOnlyDictionary<string, string> variables,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask InitializeAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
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
