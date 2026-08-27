# ZFramework.Analyzers

Build-time architecture guards for BlazorHyper. The first production baseline enforces shared
ZUI naming and the reserved `Z` prefix, forbids writes from reactive computed calculations, and
rejects mutable static state or `ComponentBase` declarations in projects marked as LivePlugin.

Set `BlazorHyperPluginGrade` to `LivePlugin` and expose it with MSBuild `CompilerVisibleProperty`
so plugin-only diagnostics are active. The `z plugin new` template does this automatically.
