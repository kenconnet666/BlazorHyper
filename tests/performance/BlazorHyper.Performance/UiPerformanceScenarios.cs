using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Zui.Behaviors;
using Zui.Blazor;
using Zui.Css;
using Zui.Reactivity;

namespace BlazorHyper.Performance;

internal static class UiPerformanceScenarios
{
    public static async ValueTask<IReadOnlyList<PerformanceMetric>> RunAsync()
    {
        var metrics = new List<PerformanceMetric>();
        _ = await ReactiveRegionsAsync(1).ConfigureAwait(false);
        foreach (int regions in new[] { 10, 100, 1_000 })
        {
            metrics.Add(await ReactiveRegionsAsync(regions).ConfigureAwait(false));
        }
        metrics.Add(await OrdinaryPropertyWritesAsync().ConfigureAwait(false));
        metrics.Add(await DynamicCssUpdatesAsync().ConfigureAwait(false));
        return metrics;
    }

    private static async ValueTask<PerformanceMetric> ReactiveRegionsAsync(int regionCount)
    {
        await using var host = new RegionRenderHost(regionCount);
        await host.InitializeAsync().ConfigureAwait(false);
        return await Program.MeasureAsync(
            $"reactive_regions_{regionCount}",
            $"invalidate and render {regionCount} independent ReactiveRegion instances",
            regionCount,
            async () =>
            {
                host.State.Value++;
                await host.Runtime.FlushAsync().ConfigureAwait(false);
                string html = await host.HtmlAsync().ConfigureAwait(false);
                Program.Require(
                    Count(html, ">1</span>") == regionCount,
                    $"Expected {regionCount} updated regions.");
                return Facts(
                    ("regions", regionCount),
                    ("reactions", host.Runtime.Snapshot().Reactions.Count),
                    ("htmlBytes", System.Text.Encoding.UTF8.GetByteCount(html)));
            }).ConfigureAwait(false);
    }

    private static async ValueTask<PerformanceMetric> OrdinaryPropertyWritesAsync()
    {
        var dispatcher = new ManualDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new PerformanceState();
        state.Attach(runtime);
        int invalidations = 0;
        using ReactiveReaction reaction = runtime.CreateReaction(
            "performance-property-writes",
            () =>
            {
                invalidations++;
                return ValueTask.CompletedTask;
            });
        reaction.Track(() => _ = state.Value);
        state.Value = -1;
        await runtime.FlushAsync().ConfigureAwait(false);
        state.Value = 0;
        await runtime.FlushAsync().ConfigureAwait(false);
        invalidations = 0;

        return await Program.MeasureAsync(
            "ordinary_property_writes_100k",
            "100,000 ordinary C# property writes in one reactive transaction",
            100_000,
            async () =>
            {
                runtime.Transaction(() =>
                {
                    for (int value = 1; value <= 100_000; value++) state.Value = value;
                });
                await runtime.FlushAsync().ConfigureAwait(false);
                Program.Require(state.Value == 100_000, "The final ordinary property value was lost.");
                Program.Require(invalidations == 1, "The transaction must dispatch exactly once.");
                return Facts(
                    ("finalValue", state.Value),
                    ("invalidations", invalidations),
                    ("pending", runtime.Snapshot().PendingCount));
            }).ConfigureAwait(false);
    }

    private static ValueTask<PerformanceMetric> DynamicCssUpdatesAsync()
    {
        double width = 0;
        var builder = new CssBuilder();
        builder.Width.Px(() => width);
        builder.Opacity.Number(() => width / 100_000d);
        var registry = new CssRegistry();
        using CssTemplateLease lease = registry.Acquire(
            builder.Build(new CssSourceOwner("performance", "dynamic-css")));
        string hash = lease.Program.StructuralHash;
        _ = lease.EvaluateVariables();

        return Program.MeasureAsync(
            "dynamic_css_updates_100k",
            "100,000 evaluations of two dynamic CSS slots",
            100_000,
            () =>
            {
                IReadOnlyDictionary<string, string> variables = null!;
                for (int value = 1; value <= 100_000; value++)
                {
                    width = value;
                    variables = lease.EvaluateVariables();
                }

                CssRegistrySnapshot snapshot = registry.Snapshot();
                Program.Require(variables.Count == 2, "Both CSS variables must remain bound.");
                Program.Require(snapshot.Templates.Count == 1, "Dynamic values grew the CSS template cache.");
                Program.Require(snapshot.Templates[0].StructuralHash == hash, "The structural CSS hash changed.");
                return ValueTask.FromResult(Facts(
                    ("dynamicSlots", variables.Count),
                    ("templates", snapshot.Templates.Count),
                    ("leases", snapshot.LeaseCount),
                    ("structuralHash", hash)));
            });
    }

    private static int Count(string value, string token)
    {
        int count = 0;
        int offset = 0;
        while ((offset = value.IndexOf(token, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset += token.Length;
        }
        return count;
    }

    private static IReadOnlyDictionary<string, object?> Facts(
        params (string Key, object? Value)[] values) =>
        values.ToDictionary(static item => item.Key, static item => item.Value, StringComparer.Ordinal);

    private sealed class RegionRenderHost : IAsyncDisposable
    {
        private readonly int _regionCount;
        private readonly ServiceProvider _provider;
        private readonly AsyncServiceScope _scope;
        private readonly HtmlRenderer _renderer;
        private HtmlRootComponent? _root;

        public RegionRenderHost(int regionCount)
        {
            _regionCount = regionCount;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddScoped<ReactiveRuntime>(_ => new ReactiveRuntime(new ManualDispatcher()));
            services.AddScoped<ICssBrowserBridge, NullCssBrowserBridge>();
            services.AddScoped<IBehaviorBrowserBridge, NullBehaviorBrowserBridge>();
            services.AddZuiRuntime();
            _provider = services.BuildServiceProvider();
            _scope = _provider.CreateAsyncScope();
            Runtime = _scope.ServiceProvider.GetRequiredService<ReactiveRuntime>();
            _renderer = new HtmlRenderer(
                _scope.ServiceProvider,
                _scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        }

        public PerformanceState State { get; } = new();
        public ReactiveRuntime Runtime { get; }

        public async ValueTask InitializeAsync()
        {
            _root = await _renderer.Dispatcher.InvokeAsync(
                () => _renderer.RenderComponentAsync<ZuiView>(
                    ParameterView.FromDictionary(
                        new Dictionary<string, object?>
                        {
                            [nameof(ZuiView.State)] = State,
                            [nameof(ZuiView.Compose)] = (Action<Ui>)(ui =>
                            {
                                for (int index = 0; index < _regionCount; index++)
                                {
                                    ui.REACTIVE($"region-{index}", region =>
                                        region.SPAN(State.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                                }
                            })
                        })))
                .ConfigureAwait(false);
            State.Value = 1;
            await Runtime.FlushAsync().ConfigureAwait(false);
            State.Value = 0;
            await Runtime.FlushAsync().ConfigureAwait(false);
        }

        public Task<string> HtmlAsync()
        {
            HtmlRootComponent root = _root ?? throw new InvalidOperationException("Render host is not initialized.");
            return _renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        }

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync().ConfigureAwait(false);
            await _scope.DisposeAsync().ConfigureAwait(false);
            await _provider.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class ManualDispatcher : IReactiveDispatcher
    {
        public void Post(Func<ValueTask> work)
        {
        }
    }

    private sealed class NullCssBrowserBridge : ICssBrowserBridge
    {
        public ValueTask QueueVariablesAsync(
            string sessionId,
            string nodeId,
            CssCspMode mode,
            IReadOnlyDictionary<string, string> variables,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask InitializeAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class NullBehaviorBrowserBridge : IBehaviorBrowserBridge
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

[ReactiveState]
internal sealed partial class PerformanceState : ReactiveObject
{
    [ReactiveProperty]
    private int _value;
}
