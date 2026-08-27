# Zui.Generators

Incremental source generators for the ordinary-C# reactive state surface. Annotated private
fields become normal strongly typed properties (`state.Count`); no Signal/ref container and no
public `.Value` API is generated. Computed properties retain synchronous fine-grained dependency
tracking through the same `ReactiveObject` runtime.

Application pages use `ZRouteAttribute` and `IZRoutePage<TState>`. The generator emits a public,
IntelliSense-hidden Blazor adapter because Blazor discovers only exported routable component
types. The authored page remains an ordinary DI-constructed C# class; the adapter owns its state,
cancellation, disposal, title, and stable `ZuiView` renderer.
