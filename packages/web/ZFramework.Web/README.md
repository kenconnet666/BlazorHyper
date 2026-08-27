# ZFramework.Web

Stable web host surfaces for LivePlugins: typed route patterns, `PluginPage` composers,
render-acknowledged `PluginOutlet` generation switching, generation-leased API handlers,
and content-hashed asset streaming. Page/API/asset registrations live in the same immutable
plugin contribution snapshot as capabilities, so staging failures never leak candidate
routes into the active application.
