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
