# ZFramework.Plugins

Dependency-aware LivePlugin runtime with immutable graph snapshots, typed capability
resolution, explicit Pending reasons, provider-first activation, consumer-first retirement,
reverse awaited Effects, generation leases, health probation, atomic swaps, last-known-good
retention, and rollback when old leases fail to drain.

The runtime also includes deterministic directory hashing, ECDSA-P256 signatures, archive
path/symlink/size policies, immutable staging directories, collectible AssemblyLoadContext
sources with shared-contract resolution, bounded unload audits, and explicit HotState
capture/restore before probation.

`PluginStore` provides production operations above those primitives: trusted signer PEMs,
immutable archive/stage paths keyed by plugin/version/content hash, revisioned profiles, atomic
active and last-known-good pointers, cross-process mutation locking, startup re-verification,
manual rollback, fail-start recovery, orphan temporary detection, and bounded metadata parsing.
Disabled profile entries are still verified by `doctor`; only enabled entries become runtime
sources.
