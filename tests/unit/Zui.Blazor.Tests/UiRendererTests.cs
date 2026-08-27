using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Zui.Css;
using Zui.Behaviors;
using Zui.Dom;
using Zui.Reactivity;

namespace Zui.Blazor.Tests;

public sealed class UiRendererTests
{
    [Fact]
    public void Metadata_update_bus_is_reversible_and_reports_updated_types()
    {
        IReadOnlyList<Type>? observed = null;
        int calls = 0;
        using IDisposable subscription = ZuiMetadataUpdateHandler.Subscribe(types =>
        {
            calls++;
            observed = types;
        });

        ZuiMetadataUpdateHandler.UpdateApplication([typeof(UiRendererTests)]);
        Assert.Equal(1, calls);
        Assert.Equal(typeof(UiRendererTests), Assert.Single(observed!));

        subscription.Dispose();
        ZuiMetadataUpdateHandler.UpdateApplication([typeof(string)]);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Generated_dom_catalog_covers_html_svg_and_aria()
    {
        Assert.Equal(134, typeof(HtmlTags).GetProperties().Length);
        Assert.Equal(63, typeof(SvgTags).GetProperties().Length);
        Assert.Equal(147, typeof(DomAttributes).GetProperties().Length);
        Assert.Equal("div", HtmlTags.Div.Name);
        Assert.Equal("foreignObject", SvgTags.ForeignObject.Name);
        Assert.Equal("aria-label", DomAttributes.AriaLabel.Value);
    }

    [Fact]
    public async Task Pure_csharp_dsl_renders_typed_dom_css_and_svg()
    {
        await using TestHost host = CreateHost();
        var state = new RenderState { Width = 320 };
        HtmlRootComponent root = await host.RenderAsync(
            state,
            ui =>
            {
                ui.DIV(panel =>
                {
                    panel.Attributes.Id("dashboard");
                    panel.Attributes.Role("main");
                    panel.Attributes.AriaLabel("Dashboard");
                    panel.Css(css =>
                    {
                        css.Display.Grid();
                        css.Width.Px(() => state.Width);
                        css.Gap.Rem(1);
                        css.Hover(hover => hover.Opacity.Number(0.9));
                    });

                    panel.H1("Customers");
                    panel.BUTTON("Save", button =>
                    {
                        button.Attributes.ButtonType(HtmlButtonType.Submit);
                        button.Attributes.Disabled(state.Disabled);
                    });
                    panel.SVG(svg =>
                    {
                        svg.Attributes.AriaLabel("Status");
                        svg.CIRCLE(circle =>
                        {
                            circle.Attributes.Set(DomAttributeName.Unsafe("cx"), "8");
                            circle.Attributes.Set(DomAttributeName.Unsafe("cy"), "8");
                            circle.Attributes.Set(DomAttributeName.Unsafe("r"), "6");
                        });
                    });
                });
            });

        string html = await host.HtmlAsync(root);

        Assert.Contains("<div id=\"dashboard\" role=\"main\" aria-label=\"Dashboard\"", html, StringComparison.Ordinal);
        Assert.Contains(">Customers</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<button type=\"submit\"", html, StringComparison.Ordinal);
        Assert.Contains(">Save</button>", html, StringComparison.Ordinal);
        Assert.Contains("<svg", html, StringComparison.Ordinal);
        Assert.Contains("<circle cx=\"8\" cy=\"8\" r=\"6\"", html, StringComparison.Ordinal);
        Assert.Contains("data-zui-node", html, StringComparison.Ordinal);
        Assert.Contains("class=\"z-", html, StringComparison.Ordinal);
        Assert.Contains("320px", html, StringComparison.Ordinal);
        Assert.Contains("@layer zui.instance", html, StringComparison.Ordinal);
        Assert.Contains("data-zui-session=", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Signal", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Render_fragment_can_be_composed_inside_a_typed_ui_tree()
    {
        await using TestHost host = CreateHost();
        RenderFragment fragment = builder =>
        {
            builder.OpenElement(0, "strong");
            builder.AddContent(1, "Route content");
            builder.CloseElement();
        };
        HtmlRootComponent root = await host.RenderAsync(
            new RenderState(),
            ui => ui.DIV(container => container.FRAGMENT(fragment)));

        Assert.Contains("<div", await host.HtmlAsync(root), StringComparison.Ordinal);
        Assert.Contains("<strong>Route content</strong>", await host.HtmlAsync(root), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_views_publish_css_and_reactive_diagnostics_by_session()
    {
        await using TestHost host = CreateHost();
        var state = new RenderState { Width = 24 };
        _ = await host.RenderAsync(
            state,
            ui => ui.DIV(node => node.Css(css => css.Width.Px(() => state.Width))));

        ZuiSessionDiagnostics session = Assert.Single(host.Diagnostics.Snapshot().Sessions);
        Assert.Single(session.Css.Templates);
        Assert.NotEmpty(session.Reactive.Reactions);
        Assert.Null(session.Reactive.LastDispatchError);
    }

    [Fact]
    public async Task Ordinary_property_change_updates_markup_without_rule_growth()
    {
        await using TestHost host = CreateHost();
        var state = new RenderState { Width = 100 };
        int composeCount = 0;
        HtmlRootComponent root = await host.RenderAsync(
            state,
            ui =>
            {
                composeCount++;
                ui.DIV(panel => panel.Css(css => css.Width.Px(() => state.Width)));
            });

        Assert.Contains("100px", await host.HtmlAsync(root), StringComparison.Ordinal);

        for (int width = 101; width <= 200; width++)
        {
            state.Width = width;
            await host.Runtime.FlushAsync(TestContext.Current.CancellationToken);
        }

        string html = await host.HtmlAsync(root);
        CssRegistrySnapshot snapshot = host.CssRegistry.Snapshot();
        Assert.Contains("100px", html, StringComparison.Ordinal);
        Assert.Equal("200px", Assert.Single(host.BrowserBridge.LatestValues.Values));
        Assert.Equal(1, composeCount);
        Assert.Single(snapshot.Templates);
        Assert.Equal(1, snapshot.LeaseCount);
    }

    [Fact]
    public async Task Reactive_region_invalidates_locally_without_recomposing_the_page()
    {
        await using TestHost host = CreateHost();
        var state = new RenderState();
        int pageComposes = 0;
        int regionComposes = 0;
        HtmlRootComponent root = await host.RenderAsync(
            state,
            ui =>
            {
                pageComposes++;
                ui.H1("Counter");
                ui.REACTIVE("counter", region =>
                {
                    regionComposes++;
                    region.SPAN(
                        state.Count.ToString(),
                        span => span.Css(css => css.Color.Color(CssColor.Hex(0x336699))));
                });
            });

        Assert.Contains(">0</span>", await host.HtmlAsync(root), StringComparison.Ordinal);
        Assert.Equal(1, pageComposes);
        Assert.Equal(1, regionComposes);

        state.Count = 1;
        await host.Runtime.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Contains(">1</span>", await host.HtmlAsync(root), StringComparison.Ordinal);
        Assert.Equal(1, pageComposes);
        Assert.Equal(2, regionComposes);
        Assert.Contains("@layer zui.instance", await host.HtmlAsync(root), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strict_csp_uses_nonce_and_never_emits_inline_style_attributes()
    {
        await using TestHost host = CreateHost();
        var state = new RenderState { Width = 48 };
        var options = new ZuiRenderOptions(
            IncludeDiagnosticMarkers: false,
            Css: new CssBuildOptions(CssLayer.Instance, CssCspMode.Strict, 32),
            StyleNonce: "test-nonce");

        HtmlRootComponent root = await host.RenderAsync(
            state,
            ui => ui.DIV(element =>
                element.Css(css => css.Width.Px(() => state.Width))),
            options);
        string html = await host.HtmlAsync(root);

        Assert.Contains("data-zui-style", html, StringComparison.Ordinal);
        Assert.Contains("nonce=\"test-nonce\"", html, StringComparison.Ordinal);
        Assert.Contains("48px", html, StringComparison.Ordinal);
        Assert.DoesNotContain(" style=\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_class_and_style_attributes_cannot_bypass_owned_paths()
    {
        await using TestHost host = CreateHost();
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await host.RenderAsync(
                state: null,
                ui => ui.DIV(element =>
                    element.Attributes.Set(DomAttributes.Style, "display:none"))));
    }

    [Fact]
    public async Task Typed_behaviors_emit_only_session_scoped_markers_and_sync_serialized_options()
    {
        await using TestHost host = CreateHost();
        HtmlRootComponent root = await host.RenderAsync(
            state: null,
            ui => ui.INPUT(input => input.Behavior(
                ZBuiltInBehaviors.AutoFocus,
                new ZAutoFocusOptions(SelectAll: true))));
        string html = await host.HtmlAsync(root);

        Assert.Contains("data-zui-behavior-node", html, StringComparison.Ordinal);
        Assert.Contains("data-zui-session", html, StringComparison.Ordinal);
        Assert.DoesNotContain("selectAll", html, StringComparison.Ordinal);
    }

    private static TestHost CreateHost()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<CssRegistry>();
        services.AddScoped<ReactiveRuntime>(_ => new ReactiveRuntime(new ManualDispatcher()));
        services.AddScoped<RecordingCssBrowserBridge>();
        services.AddScoped<ICssBrowserBridge>(provider =>
            provider.GetRequiredService<RecordingCssBrowserBridge>());
        services.AddScoped<IBehaviorBrowserBridge, RecordingBehaviorBrowserBridge>();
        services.AddZuiRuntime();
        return new TestHost(services.BuildServiceProvider());
    }

    private sealed class RecordingBehaviorBrowserBridge : IBehaviorBrowserBridge
    {
        public ValueTask SynchronizeAsync(
            string sessionId,
            IReadOnlyList<ZBehaviorNodeSnapshot> nodes,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeSessionAsync(
            string sessionId,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class ManualDispatcher : IReactiveDispatcher
    {
        public void Post(Func<ValueTask> work)
        {
        }
    }

    private sealed class RecordingCssBrowserBridge : ICssBrowserBridge
    {
        private readonly Lock _gate = new();
        private Dictionary<string, string> _latest = new(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, string> LatestValues
        {
            get
            {
                lock (_gate)
                {
                    return new Dictionary<string, string>(_latest, StringComparer.Ordinal);
                }
            }
        }

        public ValueTask QueueVariablesAsync(
            string sessionId,
            string nodeId,
            CssCspMode mode,
            IReadOnlyDictionary<string, string> variables,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                foreach ((string name, string value) in variables)
                {
                    _latest[name] = value;
                }
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask InitializeAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class TestHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly AsyncServiceScope _scope;
        private readonly HtmlRenderer _renderer;

        public TestHost(ServiceProvider provider)
        {
            _provider = provider;
            _scope = provider.CreateAsyncScope();
            IServiceProvider services = _scope.ServiceProvider;
            Runtime = services.GetRequiredService<ReactiveRuntime>();
            CssRegistry = services.GetRequiredService<CssRegistry>();
            Diagnostics = services.GetRequiredService<ZuiDiagnosticsRegistry>();
            BrowserBridge = services.GetRequiredService<RecordingCssBrowserBridge>();
            _renderer = new HtmlRenderer(
                services,
                services.GetRequiredService<ILoggerFactory>());
        }

        public ReactiveRuntime Runtime { get; }
        public CssRegistry CssRegistry { get; }
        public ZuiDiagnosticsRegistry Diagnostics { get; }
        public RecordingCssBrowserBridge BrowserBridge { get; }

        public Task<HtmlRootComponent> RenderAsync(
            ReactiveObject? state,
            Action<Ui> compose,
            ZuiRenderOptions? options = null) =>
            _renderer.Dispatcher.InvokeAsync(
                () => _renderer.RenderComponentAsync<ZuiView>(
                    ParameterView.FromDictionary(
                        new Dictionary<string, object?>
                        {
                            [nameof(ZuiView.State)] = state,
                            [nameof(ZuiView.Compose)] = compose,
                            [nameof(ZuiView.Options)] = options
                        })));

        public Task<string> HtmlAsync(HtmlRootComponent root) =>
            _renderer.Dispatcher.InvokeAsync(root.ToHtmlString);

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _scope.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }
}

[ReactiveState]
public sealed partial class RenderState : ReactiveObject
{
    [ReactiveProperty]
    private double _width;

    [ReactiveProperty]
    private bool _disabled;

    [ReactiveProperty]
    private int _count;
}
