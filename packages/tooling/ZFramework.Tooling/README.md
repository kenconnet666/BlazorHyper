# ZFramework.Tooling

The single Roslyn package for BlazorHyper applications and plugins. It combines architecture and
safety diagnostics (`ZFramework.Analyzers`) with deterministic plugin manifest generation
(`ZFramework.Generators`). Both execute in the compiler, target `netstandard2.0`, and share one
version and installation lifecycle.

Rules cover the reserved `Z` component prefix, reactive computed purity, and LivePlugin static
state/`ComponentBase` restrictions. The generator emits the strongly typed plugin manifest catalog
and deterministic source fingerprint from assembly attributes.
