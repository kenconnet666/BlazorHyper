# ZFramework.Cli (`z`)

Scaffolds buildable Interactive Server applications, LivePlugins, business views, and
Z-prefixed shared components. Also exposes doctor, development launch with explicit reflection
mode, deterministic plugin archive/hash commands, a signed plugin-store workflow, and a loopback
STDIO proxy to the running Host MCP. Repository
development can use `--framework-root`; published templates use aligned 0.1.0 packages.

Plugin operations cover trust add/remove/list, install, upgrade, enable, disable, rollback, list,
inspect, and doctor. Store mutations use atomic revision/pointer files and never edit an installed
archive or stage in place.
