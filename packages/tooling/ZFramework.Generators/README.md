# ZFramework.Generators

Generates `ZFramework.Generated.PluginManifestCatalog` from strongly typed assembly attributes.
The catalog materializes a runtime `PluginManifest` only after the package content hash is known,
and carries a deterministic source fingerprint so pack/verify can reject stale metadata.
