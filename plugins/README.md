# Auth → CRM → optional Approval vertical slice

This folder is the production-architecture acceptance slice, not a second framework implementation.

- `contracts/ZFramework.Sample.Contracts` contains only stable cross-generation DTOs and capability
  contracts.
- `Auth/ZFramework.Sample.Auth` provides the identity capability from plugin configuration.
- `Crm/ZFramework.Sample.Crm` provides ordinary-C# state, ZUI + native DSL composition, a typed
  loader and action, permission/navigation contributions, idempotent writes, an in-memory default,
  optional Npgsql persistence, and optional Redis Near Cache.
- `Approval/ZFramework.Sample.Approval` consumes CRM as an optional dependency with
  `ReloadConsumer`, demonstrating dependency-closure reload without making CRM mandatory.

CRM configuration defaults to `{ "provider": "memory" }`. PostgreSQL mode requires
`provider=postgres` and `connectionString`; Redis Near Cache is enabled by a `redis` connection
string. The plugin contributes its checksummed migration plan but never applies it during hot
reload. Operators must review and invoke `PostgresMigrationRunner.ApplyAsync` explicitly.

Live integration gates:

- `BLAZORHYPER_POSTGRES_TEST`: disposable PostgreSQL connection string.
- `BLAZORHYPER_REDIS_TEST`: disposable Redis connection string.

Without those variables, the corresponding tests are reported as skipped, never as successful.
