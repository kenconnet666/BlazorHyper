# Zui.Generators

Incremental source generators for the ordinary-C# reactive state surface. Annotated private
fields become normal strongly typed properties (`state.Count`); no Signal/ref container and no
public `.Value` API is generated. Computed properties retain synchronous fine-grained dependency
tracking through the same `ReactiveObject` runtime.
