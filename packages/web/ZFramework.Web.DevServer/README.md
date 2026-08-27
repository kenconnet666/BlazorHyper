# ZFramework.Web.DevServer

Development orchestration for the three reload boundaries:

- host method/UI changes use .NET Metadata Update and notify stable Zui views;
- LivePlugin changes run `dotnet build` into immutable stage directories and use the normal
  verified generation swap/rollback pipeline;
- root DI, middleware, HostPlugin, project graph, and runtime changes classify as host
  generation restarts.

Build output is bounded, changes are debounced, `bin/obj` loops are ignored, failed builds
never change the active profile, and every build/apply/reject operation is retained in a
bounded diagnostic timeline.

`AddZFrameworkDevelopment` registers strongly typed project descriptors, the real dotnet build
runner, one coordinator, and a hosted source watcher. Host startup waits for the initial immutable
build stages before accepting traffic. Generated manifests are reloaded from every successful
stage, so dependency/source-fingerprint changes cannot be hidden by the startup template.

Managed plugin assemblies load from streams rather than locked paths. Retiring generations delete
their stage after lifetime disposal, and development reloads perform a bounded collectible ALC
audit. Build, activation, render acknowledgement, drain, unload, or cleanup failures retain the
last-known-good snapshot and are logged with the reload operation ID.
