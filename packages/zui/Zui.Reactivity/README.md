# Zui.Reactivity

Fine-grained reactivity for ordinary C# state objects. Application code reads and writes
generated properties such as `state.Search`; it doesn't use `Signal<T>.Value`, hooks, or
`setState`.

```csharp
[ReactiveState]
public sealed partial class SearchState : ReactiveObject
{
    [ReactiveProperty]
    private string _query = "";

    [ReactiveComputed(nameof(ComputeLength))]
    public partial int Length { get; }

    private int ComputeLength() => Query.Length;
}
```

`ReactiveRuntime` tracks actual synchronous property reads, batches invalidations, supports
lazy computed properties, owned effects, and cancellation-safe asynchronous resources.
