# Plugin Context、Fiber 与 Effect 公共合同

> 状态：Approved for implementation  
> 版本：0.1  
> 适用范围：`ZFramework.Abstractions`、`ZFramework.Context`、`ZFramework.Effects`、`ZFramework.Plugins`、`ZFramework.Generations`

## 1. 不变量

1. Default ALC 只持有稳定合同、不可热卸载 Kernel 与当前不可变注册快照。
2. LivePlugin 的实现类型、实例、委托和反射元数据不得越过 generation 边界被稳定单例长期持有。
3. 插件产生的每一项注册、订阅、后台任务、浏览器引用和缓存条目都有明确 owner，并能由一个可等待的 Effect 逆向撤销。
4. 新 generation 在完整加载、依赖解析、状态恢复和 probation 成功前不可见。
5. 切换以单次原子 snapshot 交换完成；切换前失败不影响旧 generation，切换后失败触发显式 rollback。
   Page、API、Asset、Action、Inspector 等扩展全部进入同一 generation-local contribution store；不允许 Configure 阶段直接修改全局路由或静态 registry。
6. required provider 先激活、consumer 后激活；停止顺序严格相反。optional provider 不进入强制重载闭包，除非 consumer 明确选择 `ReloadOnChange`。
7. ALC 是卸载和依赖隔离边界，不是安全沙箱。v1 只接受受信任的进程内插件。

## 2. 稳定标识

公共 wire/storage 合同只使用值对象，不传递插件 `Type`：

```csharp
public readonly record struct PluginId(string Value);
public readonly record struct PluginEntryId(string Value);
public readonly record struct PluginGeneration(long Value);
public readonly record struct FiberId(Guid Value);
public readonly record struct CapabilityId(string Contract, string? Qualifier = null);
public readonly record struct EffectId(Guid Value);
public readonly record struct LeaseId(Guid Value);
```

- `PluginId` 标识包；`PluginEntryId` 标识 profile 中的稳定实例；`PluginGeneration` 在 entry 内单调增加。
- ID 构造时必须验证规范化格式，默认使用小写反向域名或 `z.*` 命名空间。
- generation 目录不可覆盖；相同 `(entry, generation)` 的内容哈希必须唯一。

## 3. Manifest 与依赖

```csharp
public sealed record PluginManifest(
    PluginId Id,
    SemanticVersion Version,
    VersionRange HostApi,
    string EntryAssembly,
    string EntryType,
    PluginGrade Grade,
    IReadOnlyList<PluginDependency> Dependencies,
    IReadOnlyList<CapabilityDeclaration> Provides,
    IReadOnlyList<CapabilityRequirement> Requires,
    ContentHash ContentHash,
    PackageSignature? Signature);
```

依赖种类：

- `Required`：缺失时 Fiber 为 `Pending`；provider replacement 进入重载闭包。
- `Optional`：缺失仍可激活；默认只通知，不重载。
- `Development`：只在 development profile 参与解析，生产 lock 不得引用。

解析器必须返回拓扑序、反向依赖索引、所有缺失项和完整循环路径；不得只返回第一个错误。锁文件固定包版本、内容哈希、签名者、依赖选择和 Host API 版本。

## 4. Typed Capability

```csharp
public sealed record Capability<TContract>(CapabilityId Id)
    where TContract : class;

public interface IPluginContext
{
    PluginOwner Owner { get; }
    EffectScope Effects { get; }
    EffectRegistration Provide<T>(Capability<T> capability, T value) where T : class;
    T Require<T>(Capability<T> capability) where T : class;
    T? Get<T>(Capability<T> capability) where T : class;
}
```

- capability contract 类型必须来自稳定 Abstractions 程序集。
- provider value 可以属于 plugin generation，但只能通过 generation-aware proxy/lease 暴露给 consumer。
- `Require` 在 mount 前由解析器保证；运行中 provider 被撤销后，不允许悄悄返回旧实例。
- 注册表读路径使用不可变 snapshot；写路径只发生在 stage/swap/retire transaction 内。

## 5. Fiber 状态机

```text
Pending -> Staging -> Loading -> Probation -> Active
                         |          |
                         +-> Failed <-+
Active -> Quiescing -> Unloading -> Disposed
Active/Probation -> RollingBack -> RolledBack
```

允许的转移由单一状态机对象校验。重复 mount、非法跳转和并发 transition 必须失败并记录 timeline，不能被视为幂等成功。

每个 Fiber 持有：

- owner、manifest、generation 和配置快照；
- resolved provider bindings；
- root `EffectScope`；
- lease counter 与逐类统计；
- HotState checkpoint；
- activation/health/probation 结果；
- last failure 与 reload correlation ID。

## 6. Effect 合同

```csharp
public interface IEffect : IAsyncDisposable
{
    EffectId Id { get; }
    PluginOwner Owner { get; }
    string Kind { get; }
}

public sealed class EffectScope : IAsyncDisposable
{
    public EffectRegistration Add(string kind, Func<CancellationToken, ValueTask> undo);
    public EffectScope CreateChild(string name);
}
```

- `Add` 成功后立即进入 scope；注册失败不得留下半注册状态。
- scope 关闭后拒绝新 Effect。
- 默认按创建顺序严格逆序、逐项 await 撤销；失败会继续撤销剩余项并聚合异常。
- child scope 先于 parent 自身资源释放。
- 并行释放只能通过显式 `ParallelEffectGroup`，并要求资源互不依赖。
- cancellation 用于限制单项 teardown 时间，不得跳过最终清理记录。

## 7. Generation Lease

```csharp
public enum LeaseKind { UiSession, RenderBatch, ApiRequest, Job, JsCallback, Stream, Effect, Resource }

public interface IGenerationLease : IAsyncDisposable
{
    LeaseId Id { get; }
    PluginOwner Owner { get; }
    LeaseKind Kind { get; }
}
```

- registry 返回任何 generation 实现前必须先获取相应 lease。
- Quiescing 后禁止新 lease；已有 lease 在 deadline 内 drain。
- 超时后由策略终止 job/resource、断开 streaming 或要求慢 circuit 刷新；不得无限等待。
- 每个未释放 lease 都必须可通过诊断 API 定位创建时间、kind、correlation 和可选 source。

## 8. Generation Swap

单节点算法：

1. 将包复制到新的只读 stage 目录并验证 SHA-256、签名、路径、MIME、Host API 和 lock。
2. 创建 collectible ALC，加载 manifest entry，拒绝 stable contract 的重复私有副本。
3. 解析候选 effective graph 和 required consumer closure。
4. provider-first 创建 staged Fibers，执行 mount、配置验证、HotState dry restore、health 与 probation。
5. 预安装新 CSS/asset 并取得 browser/host acknowledgement。
6. 捕获旧 source state，形成一次不可变 `RuntimeSnapshot`。
7. 原子交换 active snapshot；通知 PageSession 切换。
8. 将旧闭包置为 Quiescing，consumer-first drain、dispose Effects、卸载 ALC。
9. 使用 WeakReference + bounded GC audit 验证可回收；失败进入 leak report，不删除 generation 目录。

pre-swap 任一步失败都销毁候选并保持旧 snapshot。post-swap 失败必须切回上一个 last-known-good snapshot；回滚本身失败时进入 degraded 状态并阻止继续自动发布。

## 9. HotState

- 默认只迁移显式注册的普通 source state 属性；Computed、Effect、Resource 结果和服务对象全部重建。
- codec 必须来自稳定合同并有 schema version、size budget、redaction policy 和 migration chain。
- checkpoint 禁止包含 credential、token、连接、句柄、`Type`、`Assembly`、delegate、Task、Timer 和 JS reference。
- 字段重命名必须声明稳定 key/alias；类型变化必须声明 migration。
- restore 先在候选对象图执行，成功后才允许 swap。

## 10. HostPlugin 与生产门

HostPlugin 可以修改 root DI、middleware、auth handler、EF model 或声明 Blazor Component，其结构变化只承诺 Host Generation Restart。不得伪装成 LivePlugin 进行 ALC swap。

开放第三方 Plugin SDK 前必须通过：

- required/optional/development DAG、循环与缺失诊断；
- provider-first mount、consumer-first teardown；
- 失败 stage 和 probation 保持旧 generation；
- atomic swap 与 rollback；
- UI/API/job/stream lease drain；
- Effect 全量回收；
- 1000 次 reload 无持续 heap/handle/generation 目录增长；
- production 包验证与 last-known-good 启动恢复。

当前实现验收基线补充：V1/V2 fixture 使用相同程序集名、不同不可变目录和 collectible ALC；压力测试连续完成 1000 次 generation swap，并确认 999 个退休 ALC WeakReference 全部死亡。包验收覆盖确定性目录 SHA-256、ECDSA-P256-SHA256 信任者验证、原生 DLL policy、reparse point 与 ZIP path traversal 防护。
