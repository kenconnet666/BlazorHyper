# Reactive、Page 与纯 C# UI 公共合同

> 状态：Approved for implementation  
> 版本：0.1  
> 适用范围：`Zui` 程序集中的 `Zui.Dom`、`Zui.Reactivity`、`Zui.Blazor` 命名空间，以及 `ZFramework.Web.PluginOutlet`

## 1. 渲染边界

Blazor RenderTree 是唯一通用 UI tree 和 DOM diff 引擎。BlazorHyper 不复制 retained UI tree，只在一次 Compose 中产生不可变、可诊断的 UI 指令并写入 `RenderTreeBuilder`。稳定 `PluginOutlet`、`ReactiveRegion` 和 ZUI Blazor components 位于 Default ALC；LivePlugin 页面只是普通 C# composer。

```csharp
public abstract class PluginPage : IAsyncDisposable
{
    protected internal virtual ValueTask SetupAsync(PageContext context) => default;
    public abstract void Compose(Ui ui);
    public virtual ValueTask DisposeAsync() => default;
}
```

一个 `PluginPageSession` 独占 Page、PageContext、root EffectScope、HotState scope 和 UI generation lease。Page 不得被多个 circuit 并发调用。

## 2. UI DSL

原生元素使用精确大写 tag；共享组件统一 `Z` 前缀；业务组合使用领域 PascalCase：

```text
ui.DIV / ui.BUTTON / ui.SVG    DOM primitive
ui.ZCard / ui.ZButton          shared ZUI
ui.CustomerCard                application/plugin view
```

核心节点模型：

```csharp
public readonly record struct UiCallsite(string Document, int Line, string Member, int Ordinal);
public readonly record struct UiKey(object Value);

public sealed class Ui
{
    public void Element(
        HtmlTag tag,
        Action<ElementBuilder>? compose = null,
        UiKey? key = null,
        UiCallsite callsite = default);
}
```

- public API 不接受任意 HTML 字符串；raw markup 仅存在于明确 `Unsafe` API 并默认关闭。
- tag、attribute、ARIA、event 与 CSS 都由 typed token 表示。
- RenderTree sequence 由 generator/callsite 静态分配；禁止运行期循环 `sequence++`。
- 重复节点必须有稳定 key；key 只参与同级 identity，不能泄漏业务秘密到 DOM marker。
- Development DOM marker 包含 node/region/plugin/generation/style/source 的非敏感稳定 ID，Production 默认最小化。

首个 DOM catalog 固定为 CC0-1.0 的 `@mdn/browser-compat-data` 8.0.13：生成 134 个 HTML element、63 个 SVG element（冲突项使用显式 `SVG_` 方法）和 147 个 HTML/SVG/ARIA attribute token。更新脚本校验 npm archive SHA-512 后才重写快照与访问器。

## 3. ElementBuilder

```csharp
public interface IElementBuilder
{
    AttributeBuilder Attributes { get; }
    CssBuilder Css { get; }
    void Text(string? value);
    void Child(Action<Ui> compose);
    void On<TEvent>(DomEvent<TEvent> @event, Func<TEvent, ValueTask> handler);
    void Use<TOptions>(Behavior<TOptions> behavior, TOptions options);
}
```

事件 handler 自动进入 reactive transaction、持有 render/event lease，并在 owner scope 结束时撤销。Behavior/Attachment 必须返回 Effect，不允许隐藏永久 JS callback。

## 4. 普通 C# 对象响应模型

业务 authoring API 只暴露普通对象和属性，禁止 `Signal<T>.Value`、`ref.Value`、Hook 顺序、`setState` 和 reducer ceremony：

```csharp
[ReactiveState]
public sealed partial class CustomerState
{
    [ReactiveProperty]
    private string _search = "";

    [ReactiveProperty]
    private CustomerId? _selected;

    public int VisibleCount => Customers.Count;
    public IReadOnlyList<CustomerSummary> Customers { get; internal set; } = [];
}

var state = new CustomerState();
state.Search = "Ada";
string search = state.Search;
```

Generator 从 `_search` 生成普通 `Search` 属性，并在 getter/setter 中调用内部 `ReactiveCell`。手写状态可以继承低层 `ReactiveObject` 并在属性 getter/setter 调用 protected `Read`/`Write`，但调用者看到的仍是普通属性。

普通 computed getter 读取响应属性时会自然建立依赖。昂贵计算可使用生成式 `[ReactiveComputed]` 获得 lazy memoization，但对调用者仍是普通只读属性，不返回 wrapper。

读取规则：属性 getter 把内部 cell 注册到当前 observer；observer 每次执行都建立新 dependency set，再与旧集合做差量订阅。异步延续不自动延长 tracking scope，必须通过 Resource key 或显式 snapshot。

写入规则：

- 默认使用 `EqualityComparer<T>.Default`；相等赋值不递增内部 version。
- 每个响应对象只能由一个 scheduler domain 拥有；跨 circuit 写入通过 domain dispatcher marshal。
- Computed 计算期间写响应属性立即抛出带依赖路径的诊断。
- 观察图的重入/循环有深度和节点路径保护，不能无限递归。
- 普通 `List<T>` 的原地 `Add/Remove` 无法被透明追踪；v1 使用 immutable collection replacement 或显式 `ObservableCollection<T>` adapter，绝不假装标准集合已有深层 Proxy 语义。

## 5. Transaction 与 Scheduler

```csharp
public interface IReactiveScheduler
{
    ReactiveTransaction BeginTransaction(string? reason = null);
    ValueTask FlushAsync(CancellationToken cancellationToken = default);
}
```

最外层 transaction commit 顺序固定：

1. 合并普通属性 writes 并标记 Computed dirty；
2. 计算本轮同步请求的 Computed；
3. 批量提交 direct CSS bindings；
4. 合并并调度 affected ReactiveRegions；
5. 触发一次 Blazor render batch；
6. render acknowledgement 后运行 post-render Effects。

嵌套 transaction 只由最外层 flush。属性赋值保持普通 C# 的立即生效语义；transaction 只批处理失效通知，不伪装成数据库事务。回调抛异常时仍在退出最外层 scope 后 flush 已发生的写入，再把原异常交还调用者。

## 6. Computed 与 Effect

- 生成式 Computed lazy recompute，第一次读取或被 eager consumer 请求时计算。
- dirty Computed 在同一 transaction 内至多计算一次；dependency version 未变化可复用缓存。
- Effect 只在 commit 后执行；下一次执行前先 await 上一次 teardown。
- Effect 属于 Page/Region/Fiber scope，owner 销毁时取消待执行项并 teardown。
- 未声明 owner 的 Effect 是构建/运行错误。

## 7. Resource

```csharp
public sealed class Resource<TKey, TValue> : IAsyncDisposable
{
    public ResourceState State { get; }
    public TValue? Data { get; }
    public Exception? Error { get; }
    public ValueTask RefreshAsync();
}
```

- key factory 同步追踪依赖；key version 改变先取消旧请求，再启动新请求。
- 每次请求携带递增 request version，晚到的旧结果不得覆盖当前值。
- 状态严格为 `Idle/Loading/Ready/Failed/Disposed`。
- owner disposal、generation quiesce 和 page navigation 必须取消 load token。
- error 默认作为数据暴露，不在 scheduler 中吞掉；可由 ErrorBoundary/观察面读取。

## 8. ReactiveRegion

`ReactiveRegion` 是稳定 Blazor Component，只重放自己的 composer。它保存当前动态依赖、owner、source location、render reason 和 generation UI lease。

- 普通响应属性 invalidate 只标记订阅其内部 cell 的 regions。
- 多次 invalidate 在一个 transaction 内合并。
- parent rerender 可重建 child region，但 child 更新不得强制 parent page Compose。
- region render 必须在所属 circuit dispatcher 上执行。
- region disposal 原子取消订阅、CSS bindings、Behavior 和 lease。

## 9. Hot Reload

- Metadata update：保留 Page/普通状态对象/service 实例；失效对应 Compose/CSS template；重建受影响 Computed/Effect。
- LivePlugin generation swap：捕获显式 HotState source values，创建新 PageSession，恢复 source 后重建图；旧 PageSession 在浏览器确认切换后释放。
- Host restart：将允许 checkpoint 的 route/page/source state 写入 session-scoped envelope，重连后恢复。

不得迁移 Computed 缓存、Effect delegate、Resource result、plugin service 或任意旧 generation heap。

## 10. 验收

必须覆盖：

- `if/switch/foreach + key`、嵌套 region、event、form 和 validation；
- Static SSR 与 Interactive Server 输出一致；
- 等价 Razor baseline 的 frame/diff 正确性；
- dynamic dependencies 移除旧订阅；
- lazy Computed、transaction batching、Effect teardown、Resource cancellation；
- off-circuit marshal 和 cyclic graph diagnostic；
- 10 个 circuit generation swap 后旧 UI lease/delegate 归零；
- API 测试确认业务代码无需 `.Value`、Hook 或 `setState`；
- DOM primitive、ZUI、混合树使用同一 renderer、普通属性响应图、CSS、HMR 和诊断路径。
