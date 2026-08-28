using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Zui.Blazor;
using Zui.Behaviors;
using Zui.Components;
using Zui.Css;
using Zui.Reactivity;

namespace Zui.Components.Tests;

public sealed class ZuiComponentTests
{
    [Fact]
    public void Every_public_component_entry_uses_the_reserved_Z_prefix()
    {
        string[] names = typeof(ZuiComponents).GetMethods(
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.DeclaredOnly)
            .Select(static method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(names);
        Assert.All(names, static name => Assert.StartsWith("Z", name, StringComparison.Ordinal));
        Assert.DoesNotContain("Button", names);
        Assert.DoesNotContain("Card", names);
    }

    [Fact]
    public async Task Basic_components_render_through_public_DOM_CSS_and_mix_with_native_elements()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<CssRegistry>();
        services.AddScoped<ReactiveRuntime>();
        services.AddScoped<ICssBrowserBridge, NullBridge>();
        services.AddScoped<IBehaviorBrowserBridge, NullBehaviorBridge>();
        services.AddZuiRuntime();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(
            scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        string name = "Ada";
        var rows = new[] { new Row(1, "One"), new Row(2, "Two") };

        HtmlRootComponent root = await renderer.Dispatcher.InvokeAsync(
            () => renderer.RenderComponentAsync<ZuiView>(
                ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(ZuiView.Compose)] = (Action<Ui>)(ui =>
                            ui.ZThemeProvider(ZTheme.Dark, themed =>
                            {
                                themed.ZCard(card =>
                                {
                                    card.Header(header => header.ZHeading("Profile", 2));
                                    card.Body(body =>
                                    {
                                        body.DIV(native => native.ZText("Native and ZUI mixed"));
                                        body.ZTextField("name", field =>
                                        {
                                            field.Label = "Name";
                                            field.Get = () => name;
                                            field.Set = value => name = value ?? string.Empty;
                                            field.Description = "Required field";
                                            field.Required = true;
                                        });
                                        body.ZIcon(ZIconName.Info, "Information");
                                    });
                                    card.Footer(footer => footer.ZButton("Save", button =>
                                    {
                                        button.Variant = ZButtonVariant.Primary;
                                    }));
                                });
                                themed.ZTable(
                                    rows,
                                    [new ZTableColumn<Row>("name", "Name", static row => row.Name)],
                                    static row => row.Id);
                                themed.ZDialog("Confirm", open: true, dialog => dialog.ZText("Body"));
                                themed.ZToast("Saved");
                            }))
                    })));
        string html = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);

        Assert.Contains("data-z-theme=\"true\"", html, StringComparison.Ordinal);
        Assert.Contains("data-z-component=\"card\"", html, StringComparison.Ordinal);
        Assert.Contains("data-z-component=\"text-field\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Information\"", html, StringComparison.Ordinal);
        Assert.Contains("<table", html, StringComparison.Ordinal);
        Assert.Contains("<dialog", html, StringComparison.Ordinal);
        Assert.Contains("data-z-component=\"dialog\"", html, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", html, StringComparison.Ordinal);
        Assert.Contains("--z-color-primary", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Dialog_open_state_has_one_owner(bool useTopLayer, bool emitsOpenAttribute)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<CssRegistry>();
        services.AddScoped<ReactiveRuntime>();
        services.AddScoped<ICssBrowserBridge, NullBridge>();
        services.AddScoped<IBehaviorBrowserBridge, NullBehaviorBridge>();
        services.AddZuiRuntime();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(
            scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>());

        HtmlRootComponent root = await renderer.Dispatcher.InvokeAsync(
            () => renderer.RenderComponentAsync<ZuiView>(
                ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(ZuiView.Compose)] = (Action<Ui>)(ui =>
                            ui.ZDialog(
                                "Confirm",
                                open: true,
                                dialog => dialog.ZText("Body"),
                                useTopLayer: useTopLayer))
                    })));
        string html = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);

        Assert.Equal(emitsOpenAttribute, html.Contains(" open", StringComparison.Ordinal));
    }

    private sealed record Row(int Id, string Name);

    private sealed class NullBridge : ICssBrowserBridge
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
