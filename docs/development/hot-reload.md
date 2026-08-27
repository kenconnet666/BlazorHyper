# BlazorHyper 热重载开发合同

开发服务器始终选择能够保持正确性的最小边界：

| 变化 | 处理 | 状态 |
|---|---|---|
| 普通响应属性 | reactive transaction | 完全保留 |
| `() => state.Width` 等普通属性 CSS 绑定 | browser CSS variable batch | 完全保留且不 Compose 页面 |
| Host 方法体、普通 Compose、CSS factory | .NET Metadata Update | Page/服务实例保留 |
| LivePlugin `.cs/.razor/.css/.json/.js` | build + immutable stage + generation swap | 显式 HotState |
| plugin manifest/profile | composition reload | stable Entry ID 迁移 |
| root DI/middleware/HostPlugin/project graph/TFM | host generation restart | session checkpoint |
| migration | explicit migration gate | 不自动执行 |

LivePlugin 构建失败、package/hash/签名失败、Configure/Restore/Start/Probation 失败均保留
last-known-good。Snapshot subscriber（包括 `PluginOutlet`）必须确认新页面已渲染；任一迁移
失败会恢复旧 snapshot。旧 generation 只在 UI/API/job/stream/JS/resource lease 全部归零后
卸载，并可启用 bounded ALC WeakReference audit。

## Rider 与 .NET 11 Preview

Rider 2026.2 对 .NET 11 Preview 属于 basic support。当前 preview.7 Razor source generator
会调用 Rider 设计时 Roslyn 尚未提供的 `Conversion.IsUnion`，造成两条仅 IDE 可见的
`MissingMethodException`，但 `dotnet build` 本身能够成功。

仓库在 `Directory.Build.props` 中只对 `DesignTimeBuild=true` 设置：

```xml
<UseRazorSourceGenerator Condition="'$(DesignTimeBuild)' == 'true'">false</UseRazorSourceGenerator>
```

因此 Rider 设计时分析使用 Razor SDK 的兼容双阶段路径；真实 build/watch/publish 仍保持
`UseRazorSourceGenerator=true`。可用下面两条命令核对，不要把它全局关闭：

```powershell
dotnet msbuild .\apps\web\BlazorHyper.Web\BlazorHyper.Web.csproj `
  -nologo -getProperty:UseRazorSourceGenerator

dotnet msbuild .\apps\web\BlazorHyper.Web\BlazorHyper.Web.csproj `
  -nologo -p:DesignTimeBuild=true -getProperty:UseRazorSourceGenerator
```

期望结果分别为 `true` 和 `false`。

Development 的 `http` launch profile 只监听 HTTP，因此宿主不会在 Development 中启用
`UseHttpsRedirection`；Production 仍启用 HSTS 与 HTTPS 重定向。开发宿主只保留一个明确的
`http` profile；需要本地 HTTPS 时由 Rider/Kestrel 显式传入 HTTPS URL 和开发证书，不应把
HTTP profile 重定向到一个未监听的端口。

## Development plugin Harness

`BlazorHyper.Web` 在 Development 中通过 `AddZFrameworkDevelopment` 注册 Auth、CRM 和
Approval 项目。Hosted watcher 会在 Kestrel 接受流量前把三个项目构建到
`artifacts/dev-stages/<entry>/<generation>-<nonce>`，从 stage 重新读取 generated manifest
与 source fingerprint，并以 collectible generation 原子替换启动 profile。

保存 LivePlugin 的 `.cs/.razor/.json/.js/.css` 后：

1. watcher 去抖并归并 entry；
2. `dotnet build --no-restore --output <immutable-stage>`；
3. 读取新 generated manifest；
4. `PluginGenerationManager.ApplyAsync` 做 closure reload；
5. 等待浏览器 snapshot subscriber/render acknowledgement；
6. 旧 generation lease drain；
7. ALC unload audit；
8. 删除旧 stage。

编译或 activation 失败只记录 Rejected event，当前页面、API、capability 和 stage 保持不变。
Host 停止时先停止 watcher，再由 DI dispose `PluginGenerationManager`；不能使用带 shutdown
cancellation token 的空 profile swap，否则正在关闭的 circuit subscriber 会把正常退出误判为
rollback。

## Host restart checkpoint

Development 使用微软支持的手动启动形式：Blazor SDK script 设置 `autostart=false`，随后加载
`ZFramework.Web.DevServer` 的外部 bootstrap module。自定义 circuit reconnection handler
在连接中断时保存当前 location、scroll 和有 ID 的 focus target，进行 bounded
`Blazor.reconnect()`；服务器恢复但拒绝旧 circuit 时执行完整 `location.reload()`，再从
sessionStorage 恢复并删除 checkpoint。

Production 不加载此模块，也不改变 SDK 默认 Blazor startup。Checkpoint 只包含开发体验
所需的非敏感 UI 位置；业务状态仍通过普通响应对象、Plugin HotState 或显式 Resource 恢复，
不会偷偷序列化整个对象图。

参考微软官方的 [Blazor startup](https://learn.microsoft.com/aspnet/core/blazor/fundamentals/startup?view=aspnetcore-11.0)
与 [Blazor SignalR reconnection guidance](https://learn.microsoft.com/aspnet/core/blazor/fundamentals/signalr?view=aspnetcore-11.0)。
