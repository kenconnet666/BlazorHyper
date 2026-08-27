# ZFramework.Postgres

Npgsql 10 provider for explicit plugin migration plans. Plans use stable IDs and SHA-256 SQL
checksums, detect drift, distinguish additive from destructive changes, acquire a PostgreSQL
transaction advisory lock, and record application atomically. The framework never auto-applies
schema changes as part of hot reload; callers must invoke `ApplyAsync` explicitly.
