## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
ZUI1001 | Zui.Naming | Error | Public shared ZUI API must start with Z
ZUI1002 | Zui.Naming | Error | Z prefix is reserved for shared ZUI extensions
ZRX1001 | Zui.Reactivity | Error | Computed calculation cannot write reactive state
ZPL0001 | ZFramework.Plugins | Error | Plugin definition metadata is invalid
ZPL0002 | ZFramework.Plugins | Error | Plugin entry type must implement IPlugin
ZPL0003 | ZFramework.Plugins | Error | Plugin metadata IDs must be unique
ZPL2001 | ZFramework.Plugins | Error | LivePlugin cannot declare mutable static state
ZPL2003 | ZFramework.Plugins | Error | LivePlugin cannot declare ComponentBase
