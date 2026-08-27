# BlazorHyper

BlazorHyper is a Web-first, pure-C# full-stack UI framework and plugin runtime. Application and
plugin authors use normal strongly typed C# properties, typed DOM/CSS builders, and `Z`-prefixed
ZUI components. The public reactive surface intentionally has no React-style hooks/set-state and
no Vue/ref-style `.Value` container.

The repository currently targets the pinned .NET 11 preview SDK in `global.json`. Web is the only
shipping target in this baseline; later desktop/mobile targets are expected to host the same Web
components through WebView.

## Quick start

```powershell
dotnet restore .\BlazorHyper.slnx
dotnet build .\BlazorHyper.slnx -c Release --no-restore
dotnet test --solution .\BlazorHyper.slnx -c Release --no-build --no-progress
dotnet watch --project .\apps\web\BlazorHyper.Web\BlazorHyper.Web.csproj run
```

## Repository layout

- `apps/web/BlazorHyper.Web`: the single executable development/reference host. It owns ASP.NET
  Core startup, the thin Blazor routing shell, pure-C# host pages, and the sample plugin profile.
- `ui`: the three-project UI workspace (`Zui`, optional `Zui.Components`, and compile-time
  `Zui.Generators`).
- `packages/kernel|web|agent|providers|tooling`: non-UI framework packages grouped by responsibility.
- `plugins`: independently reloadable plugin examples and shared contracts.
- `tests/unit|integration|performance|plugin-fixtures`: focused tests, the N6 scale harness, and
  disposable plugin fixtures.
- `docs` and `eng`: architecture/acceptance contracts and repository automation.

The former `BlazorHyper.Client` Razor library was removed: Interactive Server has no separately
deployed browser client, so a second project only added an assembly and hot-reload boundary.
Application CSS is emitted from the typed C# runtime DSL. The two small ES modules under
`ui/Zui/wwwroot` are framework-owned browser bridges and remain auditable source.

Run the repository verification entrypoint:

```powershell
.\eng\verify.ps1
.\eng\verify.ps1 -Security
.\eng\verify.ps1 -Providers
.\eng\verify.ps1 -Performance
.\eng\verify.ps1 -ReleaseArtifacts
.\eng\verify.ps1 -Security -Performance -ReleaseArtifacts -Providers
```

## Ordinary-C# reactivity

```csharp
[ReactiveState]
public sealed partial class CustomerState : ReactiveObject
{
    [ReactiveProperty] private string _search = string.Empty;
    [ReactiveProperty] private string? _error;
    [ReactiveProperty] private int _count;
}

state.Search = "Ada";
state.Count++;
if (state.Error is not null) { /* normal C# */ }
```

Reads are tracked dynamically and writes invalidate only dependent reactions/regions. `Computed`,
transactions, effects, and resources use the same ordinary property graph. The generator preserves
nullable reference types and the analyzer rejects writes from computed calculations.

## UI layers

- `Zui` contains the complete typed HTML/SVG/CSS primitives, ordinary-C# reactivity, Blazor
  renderer, and typed owner-scoped browser behaviors. Users can build a page with `DIV`, `BUTTON`,
  and runtime CSS alone; built-ins include
  autofocus, focus trap, keyboard dismissal, and DOM-safe Top Layer portals.
- `Zui.Components`: a deliberately small shared component set (`ZCard`, `ZRow`, `ZButton`,
  `ZTextField`, `ZDialog`, `ZTable`, and related basics), built only from those public primitives.

Low-level elements, runtime CSS, behaviors, ZUI components, and business compositions can be mixed
in one tree without separate renderers or state models.

## Plugin lifecycle

LivePlugin pages are ordinary `PluginPage.Compose(Ui)` objects rather than plugin-owned
`ComponentBase` instances. The runtime provides:

- typed capabilities, dependency graph, pending fibers, reversible effect scopes, and generation
  leases;
- atomic generation swap, rollback, HotState, dependency-closure reload, and collectible ALC audit;
- generated manifest/source fingerprint, deterministic package hashing, ECDSA-P256 signing bound
  to manifest metadata, safe archive staging, and production verification;
- page/API/static-asset atomic registries, typed loaders/actions, permission/navigation
  contributions, PostgreSQL migration plans, Redis Near Cache, and multi-node generation fencing.

Create and package a plugin:

```powershell
dotnet .\packages\tooling\ZFramework.Cli\bin\Release\net11.0\z.dll plugin new Orders `
  --output .\plugins\Orders --framework-root $PWD

dotnet .\packages\tooling\ZFramework.Cli\bin\Release\net11.0\z.dll plugin pack `
  .\plugins\Orders\bin\Release\net11.0 .\artifacts\orders.zplugin
```

The `Auth → CRM → optional Approval` acceptance slice is documented in
[`plugins/README.md`](plugins/README.md).

Production plugin operations use a revisioned store:

```powershell
z plugin trust add company.release .\company-release-public.pem --store .\plugin-store
z plugin install .\orders.zplugin --entry orders --enable --store .\plugin-store
z plugin disable orders --store .\plugin-store
z plugin rollback --store .\plugin-store
z plugin doctor --store .\plugin-store
```

Set `BlazorHyper:PluginStore` for the Production Web Host. Every startup re-verifies the active
profile and package signatures; a failed active profile falls back to the unchanged
last-known-good revision when available.

## AI/MCP and reflection

Observation, Action, Inspector, Timeline, and Command share one internal control plane. MCP HTTP
and STDIO adapt that same snapshot API. Development reflection supports exact assembly MVID/type/
overload selection, public/private/static/instance/generic/async calls, bounded handles, TTL, audit,
and generation invalidation.

Arbitrary invocation is intentionally available for local development but is off by default:

```powershell
dotnet run --project .\apps\web\BlazorHyper.Web\BlazorHyper.Web.csproj `
  --environment Development `
  --BlazorHyper:DevReflection:Mode=Invoke
```

Development HTTP MCP accepts only loopback callers and same-origin browser requests. Production
does not register the MCP endpoint or Dev Reflection services, and a non-Off Production reflection
configuration fails before startup. Observation and Action request/response JSON is bounded before
it crosses the transport-neutral control plane.

## External integration gates

The default suite has no service dependency. To run the live providers against disposable systems:

```powershell
$env:BLAZORHYPER_REDIS_TEST = 'localhost:6379,abortConnect=false'
$env:BLAZORHYPER_POSTGRES_TEST = 'Host=localhost;Database=blazorhyper_test;Username=...;Password=...'
dotnet test --solution .\BlazorHyper.slnx -c Release --no-progress
```

When a variable is absent, the relevant test is reported as skipped, not passed. Npgsql uses one
thread-safe `NpgsqlDataSource`/pool per configured database, following the official
[Npgsql data-source guidance](https://www.npgsql.org/doc/basic-usage.html).

On this Windows/WSL environment, the reproducible gate is `.\eng\verify.ps1 -Providers`. It creates
an isolated Debian Docker Compose project, bridges only the two disposable provider ports through
temporary Windows loopback relays, runs the live Redis/PostgreSQL projects, and removes its
containers/network/volumes without touching existing Docker resources.

## Documentation

- [Architecture blueprint](docs/architecture/blazorhyper-frontend-scaffolding-blueprint.md)
- [Reactive/page/UI contract](docs/architecture/reactive-page-ui-contract.md)
- [Runtime CSS contract](docs/architecture/runtime-css-contract.md)
- [Plugin Context/Fiber/Effect contract](docs/architecture/plugin-context-fiber-effect-contract.md)
- [AI/MCP contract](docs/architecture/ai-observation-action-mcp-contract.md)
- [Performance gate](docs/development/performance.md)
- [Release artifact gate](docs/development/release-gate.md)
- [Production acceptance evidence](docs/acceptance/production-readiness-2026-08-28.md)
