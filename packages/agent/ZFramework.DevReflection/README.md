# ZFramework.DevReflection

Explicit development-only inspection and arbitrary invocation for loaded assemblies and
collectible plugin generations. Supports exact assembly/MVID/type/overload/generic locators,
public and non-public static/instance methods, constructors, fields, properties, Task,
ValueTask, ref/out values, bounded async-enumerable reads, TTL object handles, generation
invalidation, timeout/cancellation, result budgets, and full audit/timeline records.

Production with any mode other than `Off` fails at startup. Remote HTTP invoke also fails
unless a separate dangerous policy is deliberately implemented by the host.
