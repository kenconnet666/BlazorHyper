# Zui.Css

Typed runtime CSS programs backed by a pinned MDN metadata snapshot. All 669 catalogued
standard and vendor properties have generated property tokens and `CssBuilder` accessors.

```csharp
var css = new CssBuilder();
css.Display.Grid();
css.Width.Px(() => state.PanelWidth);
css.Hover(hover => hover.Transform.Set(CssValue.RawUnsafe("translateY(-2px)")));
CssProgram program = css.Build(owner);
```

Dynamic values are custom-property slots and never participate in the structural hash, so
value changes don't create new classes or stylesheet rules. Templates are deterministic,
owner-scoped, reference counted, CSP-aware, and protected by a per-callsite structural
variant limit.
