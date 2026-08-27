# Runtime CSS 公共合同

> 状态：Approved for implementation  
> 版本：0.1  
> 适用范围：`Zui` 程序集中的 `Zui.Css` 与 `Zui.Css.Metadata` 命名空间、`Zui.Generators`

实现补充（N6）：Development 保留 Fast CSS variable bridge；Production Host 强制 Strict
模式。每个 HTML response 生成 32-byte nonce，并同时用于 CSP、ImportMap 和所有 SSR
runtime stylesheet。render options 作为 Interactive Server 根参数传入 circuit，再通过
级联值交给 `ZuiView`/`PluginOutlet`，避免新 circuit scope 丢失 document nonce。Strict
浏览器更新使用 constructable stylesheet，ZUI 节点不写内联 `style` 属性。

## 1. 单一语义模型

组件库预编译样式与用户运行时样式必须产生同一个 `CssProgram`，使用同一个 metadata catalog、canonical serializer、selector/at-rule model、theme token 和 ownership model。编译期生成器是优化路径，运行时 builder 是正确性后备；两者输出必须字节级 parity。

```csharp
public sealed record CssProgram(
    CssInstruction Root,
    CssStructuralHash Structure,
    IReadOnlyList<CssDynamicSlot> Slots,
    CssSourceOwner Owner);
```

## 2. 类型系统与逃生口

公开 DSL 覆盖标准 properties、keywords、单位族、function、selector、pseudo、media、supports、container、layer、scope、keyframes、custom properties 与 SVG presentation properties。

```csharp
css.Display.Grid();
css.Gap.Rem(1);
css.Width.Clamp(CssLength.Rem(18), CssLength.Vw(60), CssLength.Rem(72));
css.Hover(x => x.Transform.TranslateY.Px(-2));
```

尚未进入 catalog 的语法只能使用显式逃生口：

```csharp
css.Property(CssPropertyName.Unsafe("future-property"), CssValue.Raw("future-value"));
css.Selector(CssSelector.Raw("&:future-pseudo()"), x => ...);
```

Raw/Unsafe 保留 source、owner 和 diagnostic，不允许绕过 serializer 直接拼接完整 `<style>`。

## 3. Canonicalization

结构签名必须独立于实例动态值，包含：

- catalog version；
- property/selector/at-rule token；
- 静态值的规范序列化；
- dynamic slot 的类型、单位和位置，不含当前值；
- cascade layer；
- structure variant；
- CSP mode；
- serializer format version。

序列化固定使用 invariant culture、规范空白、排序后的声明与确定性 escaping。哈希至少 128 bit；registry 仍需比较 canonical bytes 以检测碰撞。

## 4. Dynamic Slot

```csharp
public sealed record CssDynamicSlot(
    int Index,
    CssValueKind Kind,
    string CustomProperty,
    ICssValueSource Source);
```

输出示例：

```css
.z-a1b2c3 { width: calc(var(--z-a1b2c3-0) * 1px); opacity: var(--z-a1b2c3-1); }
```

- 值改变只能更新 custom property，不能新增 class、template、rule 或 cache entry。
- 普通运行时参数默认成为 slot；generator 可证明为编译常量时才折叠进结构。
- direct binding 使用 `() => state.Width` 读取表达式订阅普通响应属性的内部 cell，并在 scheduler 的 CSS batch 阶段更新；owner 销毁时取消。业务层不接触 `Signal<T>` 或 `.Value`。
- slot serializer 必须按 value kind 验证范围、单位和 escaping，禁止任意 declaration injection。

## 5. Registry 与 Ownership

```csharp
public interface ICssRegistry
{
    CssTemplateLease Acquire(CssProgram program);
    CssRegistrySnapshot Snapshot();
}
```

模板 key 为结构哈希 + canonical bytes。每个 lease 记录 plugin entry/generation、page/view、callsite、variant、layer 和 active element/binding count。

规则桶生命周期：

1. acquire 首个 owner 时安装规则；
2. 新 generation 先安装候选规则；
3. 元素 class/variable 切换并等待 render/browser acknowledgement；
4. 最后一个旧 owner 释放后删除旧规则。

任何阶段都不得先删规则造成 FOUC。

## 6. SSR 与 Hydration

- request-local SSR registry 收集使用到的 templates，并按确定顺序输出最小 stylesheet。
- HTML 带 template revision、slot values 和 ownership marker；不得序列化内部 reactive cell/owner object。
- hydration 先认领 SSR rules，再创建 document leases；相同 canonical program 不重复插入。
- server/client catalog 或 serializer version 不一致时 fail closed，记录诊断并采用整页恢复策略。

## 7. CSP

`Fast`：slot 写入元素 `style` custom properties，要求部署允许 style attribute。  
`Strict`：元素使用稳定 `data-zui-style` identity，通过受控 stylesheet/CSSOM rule 设置变量，不依赖 inline style。

同一 C# API 在两种模式下语义一致。Production startup 校验实际 CSP 与选择模式，发现不兼容时失败而不是静默丢样式。

## 8. Cascade 与组件覆盖

层顺序固定：

```text
zui.reset -> zui.tokens -> zui.base -> zui.components
-> zui.utilities -> zui.instance -> zui.user
```

ZUI 不得依赖任意 `!important`。例外必须经过 policy、记录来源并能在 inspector 解释。复合组件通过稳定 logical part ID 暴露 CSS、attribute、behavior 和 event override；part ID 稳定不等于内部 DOM tag 永久冻结。

基础 `Zui.Components` 组件只调用公开 `Ui`/DOM/Attribute/Css/Event API，公共入口和相关 builder/type 统一 `Z` 前缀。组件验收通过反射阻止无前缀别名，并通过 SSR 混合树同时渲染 native element、ZCard、表单、Dialog、Toast、Icon 和 keyed ZTable。

## 9. Metadata Catalog

catalog 是版本化、可复现的仓库资产，包含 property、value、unit、syntax、browser compatibility 和文档来源。生成流程必须：

首个实现快照固定为 CC0-1.0 的 `mdn-data` 2.33.0，记录包 URL 与 SHA-512；当前生成 669 个标准/厂商 property token 和 `CssBuilder` 访问器。catalog 更新只能通过可复现脚本并必须重新运行 parity/growth 测试。

1. 固定上游 snapshot/revision；
2. normalize 并生成 C# token/accessor；
3. 编译 representative coverage；
4. 对照 runtime serializer 做 parity；
5. 输出落后项和 Raw 使用报告。

catalog 更新不得隐式改变既有 canonical bytes；有破坏变化时提升 serializer format version。

## 10. 诊断与限制

Inspector/snapshot 至少提供 template、canonical signature、layer、owner、callsite、slot、binding、element count、winning declaration、Raw/Unsafe 标记与最后 HMR 时间。

每个 callsite 默认最多 32 个结构 variant，可配置但必须有上限。超限时抛出包含 callsite、差异和最近 variants 的诊断，防止把动态值误入结构造成无界增长。

## 11. 验收

- representative property/value/unit/function、selector/pseudo/at-rule 覆盖；
- build-time/runtime canonical parity；
- 10 万次 signal value 更新后 class/rule/template 数量不增长；
- structure variant 有界且诊断准确；
- theme switch 只更新 tokens；
- SSR/hydration 无重复规则；
- Fast/Strict CSP；
- metadata 与 plugin generation HMR 无 FOUC；
- owner cleanup 后 template/binding/JS reference 归零；
- DOM-only、ZUI-only、混合树输出同一套 owner 和 cascade 诊断。
