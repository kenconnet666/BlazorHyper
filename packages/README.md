# Framework packages

The non-UI framework workspace keeps only boundaries with deployment, dependency, security, or
compiler-lifecycle value:

| Group | Projects | Why separate |
|---|---|---|
| `kernel` | `ZFramework.Abstractions`, `ZFramework.Plugins` | Stable plugin ABI must load without the host-only generation runtime. |
| `web` | `ZFramework.Web`, `ZFramework.Web.DevServer` | Production routing/API/assets must not require file watchers, builds, or development process orchestration. |
| `agent` | `ZFramework.Observability`, `ZFramework.DevTools` | Production observation/audit is usable without deploying MCP and arbitrary development reflection. |
| `providers` | `ZFramework.Cluster`, `ZFramework.Redis`, `ZFramework.Postgres` | Backends are optional and carry distinct contracts and third-party dependencies. |
| `tooling` | `ZFramework.Tooling`, `ZFramework.Cli` | Roslyn compiler loading is separate from the executable CLI runtime. |

MCP and development reflection share `ZFramework.DevTools`. Architecture analyzers and plugin
manifest generation share `ZFramework.Tooling`. Further merging would couple production code to
development machinery, force optional database/cache dependencies, or collapse the stable plugin
contract into its collectible host runtime.
