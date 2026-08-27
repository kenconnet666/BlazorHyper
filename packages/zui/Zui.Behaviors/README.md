# Zui.Behaviors

Typed element behaviors with serialized option boundaries, same-origin module descriptors,
owner-scoped registration leases, and browser mount/update/dispose lifecycle. Built-ins cover
auto-focus, focus trapping, escape-key dismissal events, and a DOM-safe Portal contract backed
by the browser Top Layer (`dialog.showModal` / Popover API). Portal never reparents DOM owned by
Blazor. Plugin registrations use same-origin module paths and should place the returned lease in
the plugin `EffectScope`; disposing the scope then removes the descriptor before its generation
can unload. A `JsonTypeInfo<T>` attachment overload supports trimming/NativeAOT-safe options.
