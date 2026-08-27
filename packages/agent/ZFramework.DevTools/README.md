# ZFramework.DevTools

Development control-plane adapters for BlazorHyper. The package combines two inseparable
development capabilities while retaining their public namespaces:

- `ZFramework.Mcp`: stateless Streamable HTTP and stdio MCP resources, prompts, observation/action
  tools, timelines, and conditionally published reflection tools;
- `ZFramework.DevReflection`: exact assembly/MVID/type/overload inspection, explicitly gated
  arbitrary invocation, bounded handles/results, cancellation, generation invalidation, and audit.

Reflection remains off by default and any non-off mode fails outside Development. The reusable
generation-consistent control plane stays in the separate `ZFramework.Observability` package so
production hosts can use observation and audit without deploying MCP or reflection endpoints.
