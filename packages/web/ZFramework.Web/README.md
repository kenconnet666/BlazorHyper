# ZFramework.Web

Stable web host surfaces for LivePlugins: typed route patterns, `PluginPage` composers,
render-acknowledged `PluginOutlet` generation switching, generation-leased API handlers,
and content-hashed asset streaming. Page/API/asset registrations live in the same immutable
plugin contribution snapshot as capabilities, so staging failures never leak candidate
routes into the active application.

`PluginHostOptions` and the hosted `PluginHostService` turn an explicit profile/source set into
the active runtime before the web server accepts traffic, expose `PluginHostState` for health and
diagnostics, and drain all plugins during host shutdown. `AddInProcess<TPlugin>` is deliberately a
Development/reference-host convenience; production and live development reload use verified
package or immutable build-stage sources through the same `PluginHostOptions.Add` contract.

`PluginRouteHost` is the stable framework catch-all route. It delegates application paths to
`PluginOutlet`, while the application Router keeps its own generated C# routes and adds the
framework assembly through `AdditionalAssemblies`.
