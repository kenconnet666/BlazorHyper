# BlazorHyper N1-N6 Web production-baseline acceptance

Date: 2026-08-28 (Asia/Shanghai)  
SDK: `11.0.100-preview.7.26381.103`  
Scope: Web-first Host, pure-C# UI/runtime CSS, hot reload, plugin operations, AI/MCP diagnostics,
live providers, performance, security, and release artifacts.

## Outcome

The N1-N6 Web loop is implemented and accepted. The executable Host loads a real plugin profile,
routes and authorizes plugin pages, reloads collectible plugin generations during development,
restores browser state across required Host restarts, exposes the active runtime through a single
development control plane, and uses a signed/revisioned production plugin store. Redis and
PostgreSQL have live disposable acceptance rather than environment-only skips.

The Production profile now uses strict runtime CSS, a 32-byte per-response CSP nonce shared by the
ImportMap and every runtime stylesheet, restrictive response headers, no application-owned inline
`style` attributes, and no MCP/reflection endpoint. Pack, framework-dependent publish,
self-contained partial trimming, and a real trimmed-binary smoke test are reproducible gates.

This is a production-quality **preview-SDK baseline**, not a stable 1.0 ABI declaration. The same
gate must pass on .NET 11 GA before ABI and final package/publish size are frozen.

## N1-N6 capability closure

- **N1 Host:** generated pure-C# route adapters, Auth/CRM/Approval profile activation, application
  frame, plugin routing/navigation/authorization, and framework-owned error/not-found pages.
- **N2 development harness:** project source watcher, staged collectible generation swap, minimum
  reload classification, stage cleanup, Host restart checkpoint, and browser state restoration.
- **N3 AI/debugging:** system/plugin Observation and Action catalogs, Timeline, ZUI/reactivity/CSS/
  Behavior diagnostics, live Host HTTP MCP, loopback STDIO proxy, bounded arbitrary development
  reflection, redaction, approval, audit, request/response budgets, and generation-scoped handles.
- **N4 operations:** immutable archive/stage store, trust keys, production signature verification,
  install/upgrade/enable/disable, atomic active/LKG pointers, rollback/recovery/doctor, CLI commands,
  and Production Host startup fallback.
- **N5 providers:** isolated Debian WSL Docker Compose, Windows loopback relay, Redis replay/Near
  Cache/fencing/reconnect, PostgreSQL advisory-lock migration/checksum/risk gates, and exact cleanup.
- **N6 release:** strict CSP and headers, MCP loopback/origin gating, Production reflection
  fail-fast, scale/performance harness, package-bomb limit test, vulnerability/secret scans,
  14 NuGet packages, two publish modes, trimming, trimmed executable smoke, and Chrome acceptance.

## Final automated gate

The final command was:

```powershell
.\eng\verify.ps1 -Security -Performance -ReleaseArtifacts -Providers
```

Results:

```text
Restore: passed
Release build: passed (preview SDK notice only; no compiler warnings/errors)
Default suite: 101 total, 97 passed, 4 external-provider skips, 0 failed
Live Redis rerun: 3 passed, 0 skipped, 0 failed
Live PostgreSQL rerun: 2 passed, 0 skipped, 0 failed
JavaScript syntax: 3 framework modules passed
Performance scenarios: 11 passed
NuGet packages: 14 produced
Framework-dependent publish: 12,263,443 bytes
Trimmed self-contained win-x64 publish: 128,001,600 bytes
Trimmed executable smoke: HTTP 200, production CSP present, /mcp not exposed
NuGet vulnerability audit: no known vulnerable packages in every project
Gitleaks: 37 commits / about 10.78 MB, no leaks
Trivy: 0 HIGH/CRITICAL findings
```

The four skips in the dependency-free default run are deliberate: three Redis and one PostgreSQL
case. `-Providers` then runs the complete live projects against disposable services, where Redis is
3/3 and PostgreSQL is 2/2. A skipped default case is never counted as live-provider success.

The framework-dependent and self-contained sizes are not a trimming ratio: the latter includes the
Windows .NET and ASP.NET runtimes. Their purpose is reproducibility and regression tracking within
the same publish mode.

## Performance snapshot

This single-machine Release snapshot is evidence, not a cross-machine timing contract. Functional
invariants fail the harness; timing and allocation values are recorded for same-machine regression
comparison.

| Scenario | Workload | Elapsed | Allocated |
|---|---:|---:|---:|
| ReactiveRegion | 10 | 1.21 ms | 47,656 B |
| ReactiveRegion | 100 | 2.51 ms | 407,000 B |
| ReactiveRegion | 1,000 | 25.37 ms | 3,915,472 B |
| Ordinary C# property | 100,000 writes, one dispatch | 17.26 ms | 3,224,800 B |
| Dynamic CSS | 100,000 × two slots, one template | 208.18 ms | 36,791,208 B |
| Plugin reload | 100 reloads × 100 circuit acknowledgements | 46.01 ms | 4,851,576 B |
| Capability graph | 1,000-node required chain | 89.72 ms | 3,889,888 B |
| Plugin routes | activate/index/match all 1,000 | 70.60 ms | 5,907,544 B |
| Near Cache hit | 100,000 | 23.63 ms | 5,136 B |
| Near Cache invalidation | 1,000 write/read cycles | 9.47 ms | 539,824 B |
| MCP Timeline | page/serialize 10,000 events | 88.21 ms | 8,687,352 B |

The performance work identified and fixed two scale defects before acceptance. A 1,000-node
capability graph improved from about 252 ms / 35.4 MB to the accepted 89.72 ms / 3.9 MB through
provider indexing. Activating and matching 1,000 literal routes improved from about 578 ms /
220.9 MB to 70.60 ms / 5.9 MB through an exact-route index while retaining ordered matching for
parameterized routes.

The ordinary-property scenario ends at value 100,000 with one invalidation. Dynamic CSS retains
one template, one lease, and two slots. The reload scenario ends at revision 101 with exactly 100
leases on the current generation. All performance records include managed memory, GC generation,
thread, handle, and `AssemblyLoadContext` deltas in `artifacts/performance/baseline.json`.

## Browser and CSP evidence

Chrome controlled the current Release HEAD in Production and exercised the real Interactive Server
circuit:

- page title was `BlazorHyper` and the counter changed from `0` to `1` after a real button click;
- one Blazor runtime script and zero development-bootstrap scripts were present;
- three SSR runtime `<style data-zui-runtime>` elements and three constructable stylesheets were
  active after interactivity;
- application ZUI nodes had zero inline `style` attributes;
- the warning/error console was empty.

The raw response had one CSP header. Its 32-byte nonce matched the ImportMap and all SSR runtime
style elements; `frame-ancestors 'none'`, `connect-src 'self'`, `nosniff`, frame denial, referrer,
and permissions policies were present. The render options travel from SSR into the Interactive
Server root, so circuit DI scope creation cannot lose the document nonce. Error/status-page
re-execution retrieves the same nonce through the current `HttpContext`.

A Production POST to `/mcp` returned HTML 400 through the not-found/status pipeline and never
entered MCP. Development MCP additionally rejects non-loopback callers and mismatched browser
origins. Configuring `BlazorHyper:DevReflection:Mode=Invoke` in Production was separately started
and confirmed to fail before the Host listened.

## Plugin, ALC, and package evidence

- Tests include 1,000 collectible generation swaps; all 999 retired ALC weak references collect.
- Three real packaged Auth/CRM/Approval plugin ALCs collect after the vertical slice is disposed.
- Package signatures bind canonical manifest metadata plus content/source hashes using
  ECDSA-P256-SHA256; metadata mutation with unchanged bytes fails verification.
- Archive staging rejects traversal, duplicate/unsafe paths, symbolic links, disallowed
  extensions, file-count overflow, and expanded-byte overflow.
- The production store re-verifies archives, digests, staged content, manifests, signatures, and
  trust on load; atomic pointer writes retain last-known-good recovery.

## Provider and cleanup evidence

The live gate created a unique Compose project containing only one Redis and one PostgreSQL
container, plus temporary loopback relay processes. It verified:

- Pub/Sub, stream replay and forced gap clear;
- Near Cache update/invalidate/reconnect behavior;
- concurrent generation coordinators with fencing CAS and recovery after Redis `CLIENT KILL`;
- concurrent PostgreSQL migration apply-once, repeat no-op, checksum drift rejection, and
  destructive authority gates.

The gate removed its containers, network, volumes, relays, logs, and GUID release directories.
Pre-existing zadmin PostgreSQL/Redis/Silo resources remained out of scope and unchanged.

## Deliberate boundaries

- The pinned .NET 11 SDK is preview. Repeat every gate on GA before declaring 1.0 compatibility.
- Web is the only shipping target. N7 may add one WebView host while reusing the same ZUI,
  `PluginPage`, renderer, CSS, Behavior, theme, and reactivity contracts.
- In-process plugins are trusted code. Untrusted extensions require a process/container/iframe
  boundary; collectible ALC is lifecycle isolation, not a security sandbox.
- HTTPS termination/port configuration belongs to deployment. Local Production smoke uses HTTP,
  so `UseHttpsRedirection` reports the expected missing-HTTPS-port warning without weakening the
  tested response CSP.
- The basic `Z`-prefixed component set remains intentionally small. New shared components require
  repeated real application demand rather than speculative expansion.

## Reproducible entrypoints

```powershell
.\eng\verify.ps1
.\eng\verify.ps1 -Performance
.\eng\verify.ps1 -ReleaseArtifacts
.\eng\verify.ps1 -Providers
.\eng\verify.ps1 -Security -Performance -ReleaseArtifacts -Providers
```

See `docs/development/performance.md`, `docs/development/release-gate.md`,
`docs/development/live-providers.md`, and `docs/development/plugin-store.md` for focused workflows.
