# UI workspace

The UI workspace intentionally contains three projects, reduced from eight:

| Project | Boundary reason |
|---|---|
| `Zui` | One runtime/version/hot-reload unit for reactivity, DOM, CSS metadata/runtime, behaviors, and Blazor rendering. |
| `Zui.Components` | Optional `Z*` design-system layer; applications may depend on low-level `Zui` without the component catalog. |
| `Zui.Generators` | Roslyn build-time assembly targeting `netstandard2.0`; it cannot share the runtime assembly or load lifecycle. |

`Zui` keeps internal folders and namespaces for ownership and maintainability. A folder boundary does
not imply a NuGet package, assembly, plugin generation, or independent semantic version. Test
projects remain focused by subsystem so developers can run only the tests affected by a change.
