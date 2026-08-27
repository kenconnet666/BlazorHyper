# BlazorHyper 热重载开发合同

开发服务器始终选择能够保持正确性的最小边界：

| 变化 | 处理 | 状态 |
|---|---|---|
| 普通响应属性 | reactive transaction | 完全保留 |
| `() => state.Value` CSS 绑定 | browser CSS variable batch | 完全保留且不 Compose 页面 |
| Host 方法体、普通 Compose、CSS factory | .NET Metadata Update | Page/服务实例保留 |
| LivePlugin `.cs/.razor/.css/.json/.js` | build + immutable stage + generation swap | 显式 HotState |
| plugin manifest/profile | composition reload | stable Entry ID 迁移 |
| root DI/middleware/HostPlugin/project graph/TFM | host generation restart | session checkpoint |
| migration | explicit migration gate | 不自动执行 |

LivePlugin 构建失败、package/hash/签名失败、Configure/Restore/Start/Probation 失败均保留
last-known-good。Snapshot subscriber（包括 `PluginOutlet`）必须确认新页面已渲染；任一迁移
失败会恢复旧 snapshot。旧 generation 只在 UI/API/job/stream/JS/resource lease 全部归零后
卸载，并可启用 bounded ALC WeakReference audit。
