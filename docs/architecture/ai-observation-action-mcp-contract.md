# AI Observation、Action、MCP 与开发反射合同

> 状态：Approved for implementation  
> 版本：0.1  
> 适用范围：`ZFramework.Observability`，以及 `ZFramework.DevTools` 程序集中的 `ZFramework.DevReflection`、`ZFramework.Mcp` 命名空间

实现补充（2026-08-28）：统一控制面同时接受 system-owned 与 plugin-owned registration。
system registration 的 Owner 为 null，不获取 plugin lease；plugin registration 仍绑定精确
generation 并在调用期间持有 Resource/API lease。两类 registration 共享 ID 唯一性、scope、
approval、timeout、JSON budget、redaction、audit 和 Timeline。

内建 system.runtime、system.routes、system.zui、Development-only system.reload 直接适配
PluginGenerationManager、PluginHostState、ZuiDiagnosticsRegistry、ZBehaviorRegistry 和
PluginDevelopmentCoordinator 的 Snapshot API。STDIO MCP 是当前 Host `/mcp` 的 loopback
薄代理，不再创建第二个空 PluginGenerationManager。

N6 安全补充：HTTP `/mcp` 在 endpoint 之前强制校验实际 remote IP 为 loopback；浏览器携带
`Origin` 时必须与 request scheme/host/port 完全同源。Observation 与 Action descriptor
分别声明 request/response byte budget，平台在 handler 前拒绝超限请求，并在 transport
序列化前统一 redaction/truncation。Production 配置非 Off 的 Dev Reflection 会在监听前
fail-fast，不能以“未映射 endpoint 但后台服务仍注册”的方式静默降级。

## 1. 统一控制面

MCP、内置 DevTools、CLI 和测试只能消费同一组 transport-neutral registry/snapshot；禁止各自通过反射拼装第二份运行时事实。

```csharp
public interface IObservationRegistry { ObservationRegistration Add<TRequest,TResponse>(...); }
public interface IActionRegistry { ActionRegistration Add<TRequest,TResponse>(...); }
public interface IInspectorRegistry { InspectorRegistration Add(InspectorDescriptor descriptor); }
public interface ITimelineRegistry { TimelineRegistration Add(TimelineLayerDescriptor descriptor); }
public interface ICommandRegistry { CommandRegistration Add(CommandDescriptor descriptor); }
```

所有 registration 都有 stable ID、version、owner、generation、permission、data classification、timeout、size budget、pagination 和 cancellation，并作为 owner Effect 可逆撤销。对外 catalog 来自一次不可变 snapshot。

实现约束：Observation/Action/Inspector/Command 使用 plugin generation-local contribution store；调用先固定 `PluginRuntimeSnapshot` 再获取 owner lease。权限拒绝、approval 拒绝、成功、异常和取消都进入相关 timeline/audit，不允许 MCP、DevTools 或测试绕过服务直接调用 handler。

## 2. 一致性 Envelope

```csharp
public sealed record ObservationEnvelope<T>(
    T Data,
    HostGeneration HostGeneration,
    IReadOnlyDictionary<PluginEntryId, PluginGeneration> PluginGenerations,
    long ClusterEpoch,
    DateTimeOffset CapturedAt,
    bool Truncated,
    string? NextCursor,
    RedactionSummary Redaction,
    string CorrelationId);
```

- snapshot capture 固定 active registry 指针后再读取各子系统。
- 列表有稳定排序、opaque cursor、最大深度、字段投影和 response byte budget。
- generation/epoch conditional read 可避免 AI 在重载期间混合两个世界状态。
- redaction 在 registry handler 输出后、transport 序列化前强制执行，插件不能自行关闭平台 policy。

## 3. Observation 与 Inspector

Observation 是纯读取：不得提交 transaction、刷新 Resource、获取写锁或触发隐式 lazy side effect。对违反者记录 invariant failure。

内置 observation 覆盖 system、generation、plugin/fiber/effect/lease/capability、route/action/permission、reactive graph、CSS、asset、cache、circuit、job、timeline 和 diagnostic bundle。

Inspector node 只引用稳定 ID：

```csharp
public sealed record InspectorNode(
    string Id,
    string Label,
    IReadOnlyList<InspectorTag> Tags,
    bool HasChildren,
    SourceLocation? Source,
    PluginOwner? Owner);
```

可编辑字段必须显式声明 editor schema，并转成正式 Action 执行；Inspector 不能直接写任意对象属性。

## 4. Action

```csharp
public enum ActionRisk { ReadOnly, Reversible, Stateful, Destructive, ArbitraryCodeExecution }

public sealed record ActionPolicy(
    ActionRisk Risk,
    IReadOnlySet<string> RequiredScopes,
    bool RequiresApproval,
    bool SupportsDryRun,
    TimeSpan Timeout,
    string AuditCategory);
```

每次执行校验 catalog version、caller、scope、owner generation、idempotency key、request schema 和 size budget；执行期间传播 cancellation/timeout；结果记录 correlation、affected generation、rollback descriptor 和 redaction summary。

插件卸载后其 action 从新 snapshot 消失；已开始 action 持有 generation lease，完成或取消后才能 retire。

## 5. Timeline 与审计

timeline 是 bounded structured event stream，事件包含 trace/span、host/plugin generation、fiber/page/transaction/reload ID、severity、category、payload schema version 和 redaction classification。

审计与调试 timeline 可共享事件模型，但持久化策略独立。任意 mutating Action、MCP 调用、Dev Reflection 调用、permission failure、approval 和 rollback 都必须写不可抵赖审计记录；credential 和完整参数默认不进入记录。

## 6. MCP Adapter

MCP 只是 adapter：

- Resources 映射 Observation/Inspector snapshot；
- Tools 映射 Observation 或 Action；
- Prompts 只编排已注册能力；
- progress、logging、cancellation、pagination 和 list-changed 映射内部原语。

Development 支持 stdio 与 loopback HTTP。Production 默认不启动；可选只读诊断 profile。远程 HTTP 必须 TLS、独立 audience/scopes、per-request identity，禁止 token passthrough。

当前 transport adapter 使用官方 `ModelContextProtocol` / `ModelContextProtocol.AspNetCore` 2.2.0。SDK initialize 当前支持到协议 `2025-11-25`；`2026-07-28` 不能在握手中虚报为已支持，待官方 SDK 提供后通过兼容测试升级。

MCP resource URI 和 tool name 是版本化稳定合同；内部 C# 类型名不是 wire identity。

## 7. Browser Diagnostic Bridge

Bridge 只暴露明确 observation：DOM 摘要、选中节点属性、computed style、bounding box、focus、console warning/error、failed requests、resource timing、long task、layout shift、Blazor connection 和 CSS rule presence。

- DOM marker 与 server snapshot 通过 node/region/plugin/generation/style ID 关联。
- 默认不提供任意浏览器 `eval`。
- 浏览器采集受 origin、page session、大小预算和 redaction 约束。
- Chrome 调试工具可以作为开发期外部辅助，但不能成为生产 runtime 的必需依赖。

## 8. Dev Reflection Plane

模式：`Off`、`Inspect`、`Invoke`。只有 `Development + explicit flag` 可进入 Inspect/Invoke；Production 发现非 Off 时 startup fail-fast。远程 HTTP 默认不发布 Invoke，即使宿主是 Development。

`Invoke` 必须支持 public/private/static/instance/constructor/generic/overload、field/property read-write、Task/ValueTask、bounded IAsyncEnumerable、ref/out、timeout/cancellation 和完整异常 envelope。

定位使用 assembly name + MVID + full type + method + generic args + parameter types + binding flags + generation，禁止只按方法名猜测重载。

对象只通过 handle：

```csharp
public sealed record DevObjectHandle(
    string Id,
    PluginGeneration? Generation,
    string RuntimeType,
    DateTimeOffset ExpiresAt);
```

- handle 有 TTL、owner、generation、creation audit 和显式 release。
- generation swap 先失效所有旧 handles，再允许旧 ALC unload。
- stable registry 不缓存 plugin `Type/MemberInfo`；每个 generation 使用弱引用 metadata cache。
- structured JSON 参数按明确目标类型转换；不从 root DI 自动猜参数。
- `trusted-local` 可以在本地显式授权后免逐次确认，但仍全量审计；`ask` 和 `deny` 由宿主 policy 决定。

## 9. 安全与数据分类

默认敏感字段名、attribute 与类型标记覆盖 credential、token、password、connection string、private key、cookie、authorization、个人身份信息和插件声明的业务秘密。

- snapshot/reproduction bundle 默认 redacted，并包含遗漏/截断摘要。
- SourceLocation 对远端只暴露相对路径、symbol ID 和 checksum；绝对路径仅本机 DevTools 可见。
- production action catalog 与 reflection plane 完全分离，正式 action 不能通过反射后门扩大权限。
- 所有任意代码执行能力的风险等级固定为 `ArbitraryCodeExecution`。

## 10. 验收

- MCP、DevTools、CLI、测试对同一 capture 得到相同 generation/epoch 数据；
- cursor、stable order、projection、byte budget、truncation 和 redaction；
- read-only observation 不改变系统状态；
- action scope/risk/approval/idempotency/dry-run/timeout/cancellation/audit/rollback；
- plugin swap 后 catalog 原子替换、旧调用 lease drain；
- reflection 调用 private/static/instance/generic/async/ref-out 并返回结构化结果；
- stale handle 返回 generation mismatch，metadata/handle 不阻止 ALC 回收；
- production profile 不发布 reflection 且错误配置 fail-fast；
- Browser Bridge 能把 DOM、CSS、console/network 与 server owner/source/generation 对齐；
- snapshot diff 和 `why` API 能解释 reload、pending、render、effect、CSS 与 cache 状态变化。
