# Zui

Zui is the single low-level UI runtime behind BlazorHyper. One versioned assembly contains the
ordinary-C# reactive graph, generated HTML/SVG/ARIA tokens, deterministic runtime CSS, typed
browser behaviors, and the stable Blazor renderer. Source remains separated into
`Reactivity`, `Dom`, `Css`, `Behaviors`, and `Blazor` folders and namespaces; those modules are
not separate deployment or hot-reload units.

```csharp
[ReactiveState]
public sealed partial class SearchState : ReactiveObject
{
    [ReactiveProperty] private string _query = string.Empty;
}

ui.DIV(panel =>
{
    panel.Attributes.Role("main");
    panel.Css(css => css.Width.Px(() => state.Width));
    panel.H1("Dashboard");
});
```

Dynamic CSS values update custom-property slots without recomposing the view or creating new
rules. Built-in behaviors cover autofocus, focus trapping and DOM-safe Top Layer portals. The
two ES modules under `wwwroot` are private browser bridges consumed through typed C# APIs.
