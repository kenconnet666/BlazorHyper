# Zui.Blazor

The stable Blazor renderer behind BlazorHyper's pure C# authoring surface. `Ui` exposes
generated uppercase HTML/SVG methods, typed attributes, owned runtime CSS, keyed nodes,
events wrapped in reactive transactions, and locally invalidating `REACTIVE` regions.

```csharp
ui.DIV(panel =>
{
    panel.Attributes.Role("main");
    panel.Css(css => css.Width.Px(() => state.Width));
    panel.H1("Dashboard");
});
```

`css.Width.Px(() => state.Width)` creates a direct CSS custom-property reaction and does
not recompose the view. `css.Width.Px(state.Width)` reads the ordinary property during
Compose and deliberately follows the render-driven path.
