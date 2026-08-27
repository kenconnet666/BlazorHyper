# BlazorHyper 0.1 production-baseline acceptance

Date: 2026-08-28 (Asia/Shanghai)  
SDK: `11.0.100-preview.7.26381.103`  
Scope: Web-first framework/kernel, development tooling, basic ZUI, and the Auth/CRM/Approval slice.

## Outcome

The 0.1 Web production baseline is buildable, packageable, hot-reloadable, and protected by
rollback/lifecycle/security gates. The core renderer, ordinary-C# reactivity, runtime CSS,
Behavior lifecycle, and plugin generation kernel have executable acceptance evidence rather than
documentation-only claims.

This result does **not** turn a preview SDK into GA, does not treat ALC as a sandbox, and does not
claim live Redis/PostgreSQL acceptance when those external services were not reachable.

## Automated acceptance

Latest full run before this report:

```text
Release build: 0 warnings, 0 errors
Tests: 80 total, 78 passed, 2 skipped, 0 failed
Skipped: live Redis and live PostgreSQL only (environment variables absent)
```

The suite covers:

- ordinary property generation including nullable reference preservation; dynamic dependencies,
  lazy computed values, 100,000-write batching, effect teardown, resource cancellation, and local
  reactive regions;
- typed HTML/SVG/ARIA catalogs, runtime CSS structure/value separation, 100,000 dynamic value
  updates without rule growth, CSP modes, owner cleanup, and low-level/ZUI/mixed SSR;
- typed Behavior options, same-origin modules, owner leases, SSR-safe markers, session isolation,
  and registry removal;
- dependency closure, pending/cycle evidence, rollback, HotState, lease drain, parallel snapshot
  subscribers, 10 circuit-style UI leases, effect order, generated packages, and 1,000 collectible
  generation swaps with 999 retired ALC weak references collected;
- exact development reflection selection and invocation, async/instance/private handling, TTL and
  generation-invalidated handles, unified control-plane redaction/audit, and MCP registration;
- deterministic analyzer/generator packages, real CLI-generated app/plugin builds, compile-time
  rejection of mutable LivePlugin static state, deterministic unsigned archives, signed archive
  production verification, and manifest freshness;
- Auth → CRM → optional Approval activation, ZUI CRM SSR, anonymous permission denial, typed
  loader/action, idempotent customer creation, reload closure, and three real packaged collectible
  plugin ALCs released after manager disposal;
- PostgreSQL migration checksum/risk gates and Redis Near Cache contracts. Live service cases remain
  environment-gated as described below.

## Real browser and runtime evidence

Chrome extension control exercised the published UI, not a synthetic DOM:

- AutoFocus selected `#behavior-probe` after router focus;
- `ZDialog` entered the browser Top Layer (`:modal == true`) without DOM reparenting;
- focus trap retained focus on the only dialog action;
- button and Escape both removed the dialog with no orphan and no Blazor error UI;
- `dotnet watch` changed a pure-C# `HomePage.Compose` method body twice. Chrome displayed the marker
  and its restoration without a page reload, while ordinary `HomeState.Count` stayed at `3`.

The initial physical `appendChild` portal experiment failed real event/unmount behavior and was
removed. The accepted Portal contract uses Dialog/Popover Top Layer semantics.

## Package and plugin evidence

- CRM Release output includes its private Npgsql and StackExchange.Redis runtime dependencies.
- A real CRM `z plugin pack` produced 43 files / 5,861,787 expanded bytes and a 2,222,200-byte
  archive; archive verification reproduced the same content/source hashes.
- Test archives and the production publish directory were deleted after evidence capture.
- ECDSA-P256-SHA256 signs canonical manifest metadata plus content/source hashes. Changing
  `EntryType` while keeping package bytes unchanged fails verification.
- LivePlugin package load shares only explicit stable API assemblies; Redis/Cluster/ZUI component
  implementations remain generation-private.

## Production profile evidence

`dotnet publish -c Release` succeeded. The published application started with
`ASPNETCORE_ENVIRONMENT=Production`; `/` returned HTTP 200 with the BlazorHyper page. A valid MCP
initialize request to `/mcp` was routed to `/not-found`, returned HTML 400, and the server logged
that the request reached the end of the pipeline unhandled. Therefore the development MCP/reflection
endpoint was not mapped in production.

## Security evidence

- `dotnet list BlazorHyper.slnx package --vulnerable --include-transitive`: every project reported
  no vulnerable package from `https://api.nuget.org/v3/index.json`.
- Gitleaks 8.30.1: 20 commits / about 10.46 MB scanned; no leaks found.
- Trivy 0.72.0 refreshed its vulnerability DB, scanned dependency/secret/misconfiguration inputs,
  and reported 0 HIGH/CRITICAL vulnerabilities.
- `git diff --check`, JavaScript syntax checks, Release build, and full tests are part of
  `eng/verify.ps1`.

## External verification boundary

The Windows process could not obtain a responsive Redis/PostgreSQL TCP path from the available WSL
Docker environment, and no disposable PostgreSQL image/runtime was present. The suite therefore
reports exactly two skips:

- `BLAZORHYPER_REDIS_TEST`: Pub/Sub + Stream replay + Near Cache + generation CAS.
- `BLAZORHYPER_POSTGRES_TEST`: advisory-lock migration apply-once + checksum drift.

Set those variables to disposable reachable services and rerun `eng/verify.ps1`; do not reinterpret
the skipped results as live-provider success.

## N5 follow-up: live provider acceptance

The earlier environment boundary was closed on 2026-08-28 with an isolated Debian WSL Docker
Compose project and temporary Windows loopback relays:

- Redis: 3 passed, 0 failed, 0 skipped. Evidence covers Pub/Sub, stream replay and forced gap clear,
  Near Cache reconnect, two-coordinator fencing CAS, Abort evidence, and recovery after CLIENT KILL.
- PostgreSQL: 2 passed, 0 failed, 0 skipped. Evidence covers concurrent advisory-lock apply-once,
  repeat no-op, checksum drift rejection, and destructive authority gates.

Every BlazorHyper container, network, volume, relay, and captured failure log was removed after
acceptance. The pre-existing zadmin PostgreSQL/Redis/Silo containers remained healthy and unchanged.
Use `eng/verify.ps1 -Providers` to repeat this gate.

## Deliberate boundaries and follow-on work

- .NET 11 is preview in this environment. Re-run package validation, publish, trimming, browser,
  and performance gates on the GA SDK before declaring a stable 1.0 ABI.
- WebView/WPF/MAUI is the next target slice. The current contract is intentionally Web-only, while
  keeping ZUI/DOM/CSS/Behavior APIs host-neutral enough for the planned WebView adapter.
- In-process plugins are trusted code. Untrusted extensions require a process/container/iframe
  boundary.
- The 0.1 generators cover reactive properties and plugin manifests/source fingerprints plus the
  checked-in complete DOM/CSS catalogs. Route/permission/API proxy convenience generation can grow
  without changing the underlying typed runtime contracts.
- The basic ZUI set is intentionally small; components should be added only after two real plugins
  need the same abstraction.
