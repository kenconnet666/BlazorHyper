# BlazorHyper 纯 C# Web 前端脚手架与插件运行时蓝图

> 状态：Approved / 进入分阶段实施  
> 日期：2026-08-27  
> 目标运行时：.NET 11 Preview 7（公共 ABI 在 .NET 11 RC/GA 前不承诺稳定）  
> 当前目标：Web-first；普通浏览器和后续 BlazorWebView 共用同一组件库  
> 文档性质：架构与验收基线；公共 ABI 在 .NET 11 GA 前仍允许按契约评审演进  
> 工作名称：`BlazorHyper`、CLI `z`、包名前缀 `ZFramework` / `Zui` 均为暂定

## 0. 审阅摘要

本蓝图建议把 BlazorHyper 建成一套 Web-first 的纯 C# 全栈前端脚手架与运行时。业务开发者和插件作者只接触强类型 C#；HTML、CSS、JavaScript、Blazor RenderTree、浏览器 API 和部署适配由框架内部封装。

建议审阅并冻结以下十三项方向：

1. Web DOM/CSS 是唯一 UI 后端；后续桌面和移动端使用 BlazorWebView，不发展第二套原生 UI。
2. Blazor 是唯一底层组件渲染器；不维护第二棵通用 UI retained tree。
3. 完整 typed DOM/CSS DSL 是正式用户 API；用户可直接用基础元素和完整 CSS 构建任何页面或组件。
4. ZUI 组件库必须完全建立在同一套公开 DOM/CSS/Behavior 原语上，并统一使用 `Z` 前缀；用户可只用低层 DSL、只用组件库，或在同一树中任意混用。
5. 业务页面使用纯 C# `PluginPage.Compose(Ui)`，而不是直接声明插件程序集内的 `ComponentBase`。
6. 稳定 `PluginOutlet` 和稳定 ZUI 组件留在 Default ALC；LivePlugin 页面、服务和 CSS factory 位于 collectible plugin generation。
7. 普通 C# 状态对象、生成式响应属性、Computed、Effect、Resource、ReactiveRegion 和 Transaction 构成本地细粒度响应系统；业务代码不出现 `Signal<T>.Value`、`ref.Value`、Hook 或 `setState`。
8. 运行时 CSS 是一等能力：结构模板与动态槽位分离，普通响应属性可直接绑定 CSS custom property。
9. 插件系统采用 typed Capability、Fiber、可逆 Effect、稳定 Entry ID 和依赖驱动的级联重载。
10. 热重载分为 Metadata Update、LivePlugin Generation Swap 和 Host Generation Restart 三层，并尽可能迁移状态。
11. 多节点一致性采用本地 Near Cache、版本化 invalidation/update、可重放事件日志和 active generation pointer。
12. Observation、Action、Inspector、Timeline 和 Command 构成统一 AI/DevTools 控制面；MCP 只是其协议适配器之一。
13. 反射用于生成、发现和受信任开发态诊断；开发期可显式开启任意方法调用，正式 AI action 使用强类型 schema、权限、风险等级、owner、超时、审计和取消。

## 1. 目标与成功标准

### 1.1 使用体验目标

应用和插件作者应能使用纯 C# 完成：

- 页面和布局；
- 完整 typed HTML/SVG/ARIA attribute；
- 完整 CSS property/value/unit/selector/at-rule DSL；
- 仅用 `DIV` 等基础元素与 CSS DSL 构建页面或组件；
- 使用 ZUI 高层组件；
- 在同一 UI 树中混用基础元素、CSS DSL、headless behavior 和高层组件；
- 组件组合；
- 强类型主题和样式；
- 普通 C# 对象/属性形式的响应式状态、派生值和副作用；
- 表单、验证和服务端 action；
- 页面 loader 和异步 resource；
- 路由和 URI 生成；
- 权限和导航；
- 后台任务；
- 插件能力提供与依赖；
- 插件配置；
- 运行时 CSS 和动画配置；
- Web 与未来 WebView 的平台能力调用。
- MCP resources/tools/prompts；
- 系统、插件、响应图、CSS、缓存、路由和 circuit 的 AI 可读诊断；
- 插件提供的 Inspector、Timeline、Command 和受控 Action。

业务代码不直接书写：

- `.razor`；
- HTML 字符串；
- CSS 字符串；
- JavaScript 函数名；
- URL 拼接；
- 未验证的字符串 route、permission 或 service key；
- 手工序列化协议；
- 无 owner 的 event、timer、thread 或 background task。
- React 式 Hook 顺序、`setState` 或 Vue/ref 式 `.Value` 响应 API。

但低层能力不是内部实现细节。用户始终可以显式选择：

```text
Level 0  typed DOM primitives + full CSS DSL
Level 1  DOM primitives + reusable Behavior/Attachment
Level 2  ZUI component library
Level 3  application/plugin composite components
```

四层共用同一 renderer、普通属性响应图、CSS program、theme、event、a11y、HMR 和 DevTools 体系。

### 1.2 热重载目标

正常开发保存文件后，系统应自动选择最小重载等级：

| 变化 | 目标处理 | 状态目标 |
|---|---|---|
| 普通响应属性变化 | 本地细粒度响应更新 | 完全保留 |
| CSS 动态值变化 | CSS variable 更新 | 完全保留 |
| 方法体、Compose、CSS 结构变化 | .NET Metadata Hot Reload | 页面和服务实例保留 |
| LivePlugin 结构性 rude edit | 新 plugin generation + ALC swap | 显式 HotState 迁移 |
| 插件配置/provider/依赖变化 | 受影响 Fiber closure reload | 显式 HotState 迁移 |
| HostPlugin、root DI、middleware 变化 | 新 host generation | 浏览器/session checkpoint 恢复 |
| 数据库 schema 变化 | migration gate | 不自动热换 |

建议的开发性能目标，均需真实基准确认：

- Metadata Update 到页面可见：小于 200 ms；
- 单个 LivePlugin generation swap：小于 2 s；
- Host generation restart 并恢复 route/page state：小于 5 s；
- CSS 响应属性浏览器本地绑定：单帧内批量提交；
- 值变化不得增加 CSS class、rule 或 template cache entry；
- 独立插件不得因不相关 provider 变化而重载。

### 1.3 插件系统目标

插件系统必须具备：

- 生成式 manifest；
- SemVer 与 Host API 兼容范围；
- required、optional、development dependency；
- DAG、循环路径和缺失 provider 诊断；
- provider-first 激活；
- consumer-first 停止；
- stable entry identity；
- immutable generation staging；
- SHA-256、签名和 lock file；
- staged activation；
- probation；
- atomic swap；
- rollback；
- effect ownership；
- UI/API/job lease drain；
- ALC WeakReference 验收；
- 多节点 generation 协调；
- last-known-good composition。

### 1.4 AI 与可诊断性目标

系统必须让人类 DevTools、自动化测试和 AI 使用同一套稳定诊断 API，而不是分别维护三套反射/日志胶水。

必须具备：

- 一致性 snapshot，携带 host generation、plugin generation、cluster epoch 和时间戳；
- plugin/fiber/effect/lease/capability graph；
- reactive dependency graph；
- runtime CSS template/binding/owner graph；
- route/action/API/permission/navigation catalog；
- Near Cache 命中、失效、sequence 和 reconnect 状态；
- circuit、PageSession、Resource 和 background job 状态；
- reload timeline、失败原因和 rollback 证据；
- 浏览器 DOM marker、computed style、console、network 和 performance 的受控桥接；
- source location 和 Rider/open-in-editor 支持；
- redaction、分页、大小预算、TTL 和 cache scope；
- read-only 与 mutating action 严格分级；
- 所有 AI 调用的审计记录和 correlation ID。

## 2. 明确边界

### 2.1 “纯 C#”的含义

纯 C# 是使用者合同，而不是要求框架仓库里永远没有 CSS 或 JavaScript。

允许框架内部使用：

- CSS 和 CSS custom properties；
- JavaScript ES modules；
- `ResizeObserver`、`MutationObserver`；
- Web Animations API；
- focus trap、portal 和浏览器事件桥；
- Clipboard、File Picker、WebAuthn 等浏览器能力；
- Blazor JS interop；
- Razor Class Library 静态资源。

这些能力必须由强类型 C# API 封装，例如：

```csharp
public interface IClipboard
{
    ValueTask WriteTextAsync(
        string value,
        CancellationToken cancellationToken = default);
}
```

### 2.2 Web-first 的含义

首版只实现：

- ASP.NET Core Blazor Web App；
- Static SSR；
- Interactive Server；
- 浏览器 DOM/CSS；
- PostgreSQL/Redis 等服务端 provider；
- Web plugin host。

后续扩展：

- .NET MAUI BlazorWebView；
- WPF BlazorWebView；
- WinForms BlazorWebView；
- 平台能力 DI 实现；
- 本地或远程 Application Service proxy。

不做：

- Vulkan UI；
- Canvas 作为普通组件主后端；
- 自研文本排版、焦点或无障碍树；
- 与浏览器 DOM 并行的第二套业务 UI runtime。

### 2.3 Blazor 的职责

Blazor 继续负责：

- RenderTree；
- DOM diff；
- EventCallback；
- Component 生命周期；
- circuit；
- SSR；
- streaming；
- routing shell；
- forms 和 validation 基础设施；
- WebView component host。

BlazorHyper 负责：

- 纯 C# UI authoring surface；
- 稳定 PluginOutlet；
- 细粒度响应式区域；
- runtime CSS；
- plugin context/fiber/effect；
- plugin route/action/api registry；
- generation 和热重载；
- source generator/analyzer；
- scaffolding CLI。

## 3. 研究来源与采用范围

### 3.1 Svelte 5

采用：

- 运行时读取建立依赖；
- 动态依赖集合；
- lazy derived；
- batched effects；
- effect teardown；
- 局部更新；
- source state 与 derived/effect 分离。

不照搬：

- JavaScript 深层 Proxy；
- rune 语法；
- 任意跨 `await` 自动依赖追踪。

### 3.2 SvelteKit

采用：

- server loader；
- page action；
- progressive form；
- server-only boundary；
- route/layout data；
- streaming non-critical resource；
- per-page rendering policy；
- adapter 式部署边界。

不照搬：

- 文件名即全部公共契约；
- JavaScript/TypeScript server-client 双构建；
- 前端 API URL 胶水。

### 3.3 Qwik

采用：

- resumability 思想；
- stable state slot；
- stable handler descriptor；
- dependency/subscription graph 可检查；
- source state 恢复、derived/effect 重建；
- generation 之间不迁移任意旧 heap；
- asset graph 和 revision；
- 按需恢复而不是全量重新初始化。

本项目中的映射是 Generation Resumability，而不是 server-to-browser JavaScript resumability：

```text
Plugin Generation N
  → capture stable source state
  → load Generation N+1
  → restore source state
  → rebuild derived/effects/resources/CSS bindings
```

不照搬：

- QRL JavaScript chunk loader；
- 所有 closure 跨浏览器序列化；
- 自定义客户端 runtime 替代 Blazor；
- Qwik 2 beta API。

### 3.4 DeepSeek Harness / Cordis

采用：

- Context 是 capability repository；
- provider/consumer 解耦；
- hard dependency 进入 Pending；
- provider 消失时消费者卸载；
- provider 恢复时消费者重新激活；
- Fiber 生命周期；
- 所有注册都是 reversible Effect；
- stable config entry ID；
- profile/bundle/overlay；
- import candidate before disposing current；
- dependency closure reload；
- effective graph dump；
- browser asset revision graph。

不照搬：

- flat string service namespace；
- Node ESM/CJS cache 操作；
- PENDING 静默无诊断；
- client HMR 无状态迁移和无 rollback；
- 把不可替换 kernel 伪装成普通插件。

### 3.5 Redisson `RLocalCachedMap`

采用：

- local near cache；
- `INVALIDATE` / `UPDATE` / `NONE` 同步策略；
- reconnect replay/clear；
- TTL、max idle、capacity、eviction；
- cache miss policy；
- 本地读取与远端 source of truth 分离。

扩展为：

- Pub/Sub 低延迟通知；
- Redis Stream durable replay；
- active pointer 最终校准；
- epoch/fencing token；
- 断线超过保留窗口时 namespace clear。

### 3.6 ZAdmin ICSS

采用：

- `StyleProgram` 思路；
- structure/value 分离；
- dynamic CSS slots；
- deterministic hash；
- SSR registry；
- hydration ownership；
- CSP fast/strict mode；
- module/callsite HMR ownership；
- 每 callsite 结构变体上限；
- compiler 是优化路径、runtime 是正确性后备。

### 3.7 ZEngine

采用：

- PluginManifest；
- SemVer 和 VersionRange；
- dependency DAG；
- reverse consumer closure；
- immutable generation；
- lock file；
- content hash；
- staged configure；
- HotState；
- probation；
- rollback；
- WeakReference unload audit；
- scope-owned resource；
- 1000 次 reload 压力验收方式。

不采用：

- Vulkan UI；
- 自有 UiTree 作为 Web 主渲染树；
- 引擎 JobScheduler 作为 Web framework kernel。

### 3.8 Vue Application Plugins 与 Vue DevTools

采用 Vue 应用插件提供的 app-level 扩展面思想：

- 安装一个 plugin entry；
- plugin 安装幂等；
- 注册全局组件；
- 注册 directive/behavior；
- provide/inject app-level capability；
- 安装选项在执行前完整验证；
- 插件不应滥用无类型 global properties。

映射到本框架：

```text
Vue app.use(plugin)
  → PluginContext mount entry

Vue app.component
  → stable ZUI component catalog / LivePlugin view composition

Vue app.directive
  → typed Behavior / Attachment registry

Vue app.provide/inject
  → typed Capability<T>

Vue globalProperties
  → 不直接照搬；使用显式 typed capability
```

采用 Vue DevTools 的可扩展诊断思想：

- app overview；
- page/route inspector；
- component/region tree；
- state inspector 和受控编辑；
- render/update timeline；
- asset viewer；
- router viewer；
- module graph；
- DOM inspector；
- command palette；
- custom tabs/commands；
- open source in Rider。

这些能力不单独绑定某个桌面 DevTools UI，而是由统一 Inspector/Timeline/Command registry 提供，内置 DevTools、MCP 和测试适配器共同消费。

### 3.9 Model Context Protocol

采用 MCP 的协议分层：

- Resources：系统控制的结构化状态；
- Tools：模型可发现和调用的读/写动作；
- Prompts：用户选择的诊断/修复工作流模板；
- capability negotiation；
- cancellation、progress、logging、pagination；
- HTTP authorization；
- list/read cache TTL 和 cache scope；
- 变更 notification/subscription。

MCP 不成为业务内核。框架先定义 transport-neutral Observation/Action/Inspector/Timeline/Command API，再提供 MCP adapter；否则系统会为了某一版 MCP schema 反向扭曲内部架构。

## 4. 总体架构

```text
Application / Live Plugins
Pure C# Pages, Services, State, Styles, Routes, Actions
                         │
                         ▼
┌──────────────────────────────────────────────────────────┐
│                  BlazorHyper SDK                         │
│                                                          │
│  Ui DSL  Signals  Runtime CSS  Page Loader/Action        │
│  Typed Routes  Permissions  Capabilities  Effects        │
│  Source Generators  Analyzers  HotState Metadata         │
└──────────────────────────────┬───────────────────────────┘
                               │
              ┌────────────────┴────────────────┐
              ▼                                 ▼
┌──────────────────────────┐       ┌────────────────────────┐
│ Stable Web Kernel        │       │ Plugin Generations     │
│ Default ALC              │       │ Collectible ALC        │
│                          │       │                        │
│ PluginOutlet             │       │ PluginPage composers   │
│ PluginApiGateway         │       │ Application services   │
│ ZUI Components           │       │ Runtime CSS factories  │
│ Reactive scheduler       │       │ Effects/jobs/events     │
│ CSS/Asset bridge         │       │ Config and HotState     │
│ Generation coordinator   │       │                        │
└─────────────┬────────────┘       └────────────┬───────────┘
              │                                 │
              └────────────────┬────────────────┘
                               ▼
                Blazor RenderTree / DOM / CSS
                               │
                  ┌────────────┴─────────────┐
                  ▼                          ▼
             Web Browser              BlazorWebView
```

AI/DevTools 控制面独立于业务调用面：

```text
Plugin/Reactive/CSS/Route/Cache/Circuit Runtimes
                         │
                         ▼
┌──────────────────────────────────────────────────────────┐
│ Observation / Action / Inspector / Timeline / Command   │
│ Registries                                               │
└─────────────┬──────────────────┬─────────────────────────┘
              │                  │
              ▼                  ▼
       Built-in DevTools      MCP Adapter
              │                  │
              ▼                  ▼
        Human developer      AI / IDE / Agent
```

浏览器诊断通过受控 Browser Diagnostic Bridge 汇入同一控制面；MCP 不直接操作任意浏览器全局对象。

### 4.1 最小不可热卸载 Kernel

以下项目保留在 Default ALC：

- `PluginContext` contract；
- typed `Capability<T>`；
- `PluginFiber` state machine；
- `EffectScope`；
- `GenerationManager`；
- atomic registry snapshot；
- `PluginOutlet`；
- `PluginApiGateway`；
- stable ZUI components；
- reactive scheduler；
- runtime CSS browser bridge；
- Web Asset Graph host；
- plugin package verifier；
- ALC loader；
- host hot reload coordinator。
- Observation/Action/Inspector/Timeline/Command registries；
- MCP adapter 和 DevTools bridge；
- Dev Reflection Plane 的开关、generation handle registry 和审计器。

其余横切能力尽量做成插件/provider：

- auth；
- permissions；
- navigation；
- settings；
- localization；
- jobs；
- persistence；
- Redis；
- telemetry；
- plugin manager UI。

## 5. 仓库与脚手架结构

建议目标结构：

```text
BlazorHyper/
├─ apps/
│  ├─ web/
│  ├─ plugin-manager/
│  └─ webview/                       # 后续
│
├─ packages/
│  ├─ kernel/
│  │  ├─ ZFramework.Abstractions/
│  │  ├─ ZFramework.Context/
│  │  ├─ ZFramework.Effects/
│  │  ├─ ZFramework.Plugins/
│  │  ├─ ZFramework.Generations/
│  │  ├─ ZFramework.HotReload/
│  │  └─ ZFramework.Security/
│  │
│  ├─ web/
│  │  ├─ ZFramework.Web.Hosting/
│  │  ├─ ZFramework.Web.PluginOutlet/
│  │  ├─ ZFramework.Web.ApiGateway/
│  │  ├─ ZFramework.Web.Assets/
│  │  └─ ZFramework.Web.DevServer/
│  │
│  ├─ zui/
│  │  ├─ Zui.Core/
│  │  ├─ Zui.Dom/
│  │  ├─ Zui.Reactivity/
│  │  ├─ Zui.Css.Metadata/
│  │  ├─ Zui.Css/
│  │  ├─ Zui.Css.Generators/
│  │  ├─ Zui.Css.Blazor/
│  │  ├─ Zui.Behaviors/
│  │  ├─ Zui.Components/
│  │  ├─ Zui.Browser/
│  │  └─ Zui.Generators/
│  │
│  ├─ tooling/
│  │  ├─ ZFramework.Generators/
│  │  ├─ ZFramework.Analyzers/
│  │  ├─ ZFramework.Cli/
│  │  └─ ZFramework.PluginSdk/
│  │
│  ├─ agent/
│  │  ├─ ZFramework.Observability/
│  │  ├─ ZFramework.Inspectors/
│  │  ├─ ZFramework.AgentActions/
│  │  ├─ ZFramework.DevReflection/
│  │  ├─ ZFramework.DevTools/
│  │  └─ ZFramework.Mcp/
│  │
│  └─ providers/
│     ├─ ZFramework.Postgres/
│     ├─ ZFramework.Redis/
│     ├─ ZFramework.Identity/
│     └─ ZFramework.OpenTelemetry/
│
├─ plugins/
│  ├─ auth/
│  ├─ crm/
│  ├─ approval/
│  └─ plugin-manager/
│
├─ docs/
│  ├─ architecture/
│  ├─ decisions/
│  └─ development/
│
└─ tests/
   ├─ unit/
   ├─ plugin-fixtures/
   ├─ browser/
   ├─ cluster/
   ├─ package-acceptance/
   └─ reload-stress/
```

每个业务插件默认是一个完整发布包，不拆成 frontend/backend 两个插件包：

```text
plugins/crm/
├─ CrmPlugin.cs
├─ Contracts/
├─ Pages/
├─ State/
├─ Services/
├─ Data/
├─ Assets/
├─ Migrations/
├─ Tests/
└─ Crm.csproj
```

## 6. CLI 与脚手架命令

CLI 命令 `z` 为暂定名称。

### 6.1 创建应用

```powershell
z new app MyApp
```

交互选项建议：

```text
Rendering:
  Interactive Server (recommended)
  Static SSR + Interactive Server islands

Database:
  PostgreSQL (recommended)
  SQLite development only
  None

Cluster coordination:
  Local only
  Redis/Valkey

Authentication:
  Identity + cookies
  External OIDC
  None

Samples:
  Empty
  CRM vertical slice
```

生成结果必须可构建、可测试，不生成 placeholder secret。

### 6.2 创建插件

```powershell
z plugin new crm
```

选项：

```text
Plugin grade:
  LivePlugin (recommended)
  HostPlugin

Capabilities:
  Pages
  Application services
  Runtime CSS
  Navigation
  Permissions
  Jobs
  Database migrations
  Static assets
```

### 6.3 创建组件库和组件

```powershell
z new component-library Acme.Components
z component new Card --parts Header,Body,Footer
z component new DataGrid --headless
z component inspect ZCard
z css catalog status
z css catalog update
z css parity
```

`z component new Card` 自动生成 `ZCard`；传入 `ZCard` 也可，但不得生成 `ZZCard`。应用/插件业务组合使用单独命令：

```powershell
z view new CustomerCard
```

它生成 `CustomerCard`，不自动增加 `Z` 前缀。

组件模板必须：

- 使用公开 typed DOM/CSS DSL；
- 不生成私有样式入口；
- 声明 typed parts；
- 包含 a11y baseline；
- 包含 theme 和 runtime CSS 测试；
- 包含低层 DSL 与高层组件混用示例；
- 验证 build-time/runtime `CssProgram` parity；
- 可被 Inspector/MCP 定位到源文件和 CSS owner。

### 6.4 链接源码插件

```powershell
z plugin link .\plugins\crm
z plugin unlink z.crm
```

`link` 只修改开发 profile，不改生产 lock file。

### 6.5 开发启动

```powershell
z dev
```

示例输出：

```text
Host              ACTIVE  http://localhost:5000
Profile           development
Plugin auth       ACTIVE  generation 12
Plugin crm        ACTIVE  generation 27
Plugin approval   PENDING missing IApprovalStore
CSS runtime       ACTIVE  42 templates / 6 bindings
HMR               WATCHING 4 projects
```

### 6.6 插件诊断

```powershell
z plugin list
z plugin graph
z plugin graph --effective
z plugin why z.crm
z plugin why-pending z.approval
z plugin leases z.crm
z plugin effects z.crm
z plugin reload z.crm
z plugin dump-profile
```

### 6.7 打包和安装

```powershell
z plugin pack .\plugins\crm
z plugin verify .\artifacts\z.crm.1.0.0.zplugin
z plugin install .\artifacts\z.crm.1.0.0.zplugin
z plugin activate z.crm --version 1.0.0
z plugin rollback z.crm
```

### 6.8 AI、MCP 与 DevTools

```powershell
z doctor
z inspect plugins
z inspect reactive --page z.crm/customers
z inspect css --owner z.crm
z inspect cache --namespace crm.customers
z inspect circuits
z timeline --last 30s
z snapshot create --reason "crm reload failure"
z snapshot replay .\artifacts\snapshot-42.zdiag
z mcp serve --transport stdio
z mcp serve --transport http --listen https://localhost:7443
```

开发期任意反射调用必须显式启用：

```powershell
z dev --reflection inspect
z dev --reflection invoke
```

模式：

```text
off      不发布 Dev Reflection API
inspect  可枚举 assembly/type/member/object，不可调用或修改
invoke   可调用任意静态/实例/公开/非公开方法，可读写字段/属性
```

`invoke` 模式是本地开发授权，不进入 production profile，也不随插件包声明自动开启。

## 7. 纯 C# 页面与组件模型

### 7.1 强制命名层级

#### 原生 DOM primitive

使用对应 HTML/SVG tag 的精确大写名称：

```csharp
ui.DIV(...);
ui.SPAN(...);
ui.BUTTON(...);
ui.INPUT(...);
ui.FORM(...);
ui.TABLE(...);
ui.H1(...);
ui.SVG(...);
```

看到全大写 tag 名就表示直接创建浏览器元素，不隐含 ZUI 视觉、layout、theme variant 或业务语义。

#### 公共 ZUI 组件

所有 `Zui.Components` 公共组件统一使用 PascalCase `Z` 前缀：

```csharp
ui.ZCard(...);
ui.ZRow(...);
ui.ZColumn(...);
ui.ZStack(...);
ui.ZIcon(...);
ui.ZButton(...);
ui.ZText(...);
ui.ZHeading(...);
ui.ZTextField(...);
ui.ZDataTable(...);
ui.ZDialog(...);
```

相关公共类型同步使用前缀：

```text
ZCardBuilder
ZCardParts
ZCardVariant
ZRowOptions
ZIconName
ZButtonBuilder
ZTextFieldState
```

`Z` 前缀表示该 API 属于共享 ZUI 组件库，但不表示它有私有 renderer 特权；每个 `Z*` 组件仍完全由公开 DOM/CSS/普通响应属性/Behavior 原语构建。

#### 业务和插件组合组件

业务组合不使用保留的 `Z` 前缀，使用领域名称或插件前缀：

```csharp
ui.CustomerCard(...);
ui.CustomerRow(...);
ui.CrmCustomerPicker(...);
ui.AppNavigation(...);
```

命名保留规则：

```text
ALL_CAPS exact tag  → DOM primitive
ZPascalCase         → public ZUI component
DomainPascalCase    → application/plugin composite view
```

Analyzer 必须阻止：

- ZUI 公共组件缺少 `Z` 前缀；
- 业务插件占用保留 `Z` 前缀并伪装成框架组件；
- DOM primitive 使用含糊的 `Element`、`Box` 等组件式名称；
- 同一组件同时暴露 `Card` 与 `ZCard` 两套别名。

### 7.2 三种等价使用方式

#### 只使用基础 DOM 与完整 CSS DSL

```csharp
public override void Compose(Ui ui)
{
    ui.DIV(page =>
    {
        page.Attributes.Role("main");
        page.Css(css =>
        {
            css.Display.Grid();
            css.GridTemplateColumns.Set("minmax(16rem, 24rem) 1fr");
            css.Gap.Rem(1.5);
            css.MinHeight.Dvh(100);
            css.Padding.Clamp(
                CssLength.Rem(1),
                CssLength.Vw(4),
                CssLength.Rem(3));

            css.Media(
                MediaQuery.MaxWidth(Breakpoints.Medium),
                mobile =>
                {
                    mobile.GridTemplateColumns.Set("1fr");
                });
        });

        page.ASIDE(sidebar =>
        {
            sidebar.Css(css =>
            {
                css.Position.Sticky();
                css.Top.Px(0);
            });

            sidebar.TEXT("Navigation");
        });

        page.MAIN(content =>
        {
            content.H1("Dashboard");
            content.TEXT("Everything uses public DOM/CSS primitives.");
        });
    });
}
```

#### 只使用高层组件库

```csharp
public override void Compose(Ui ui)
{
    ui.ZAppShell(shell =>
    {
        shell.Navigation(CrmNavigation.Main);

        shell.CONTENT(content =>
        {
            content.ZPageHeader("Customers");
            content.ZDataTable(_customers.Data ?? []);
        });
    });
}
```

#### 在同一树中混用

```csharp
public override void Compose(Ui ui)
{
    ui.ZCard(card =>
    {
        card.Variant.Outlined();

        card.HEADER(header =>
        {
            header.ZHeading("Customer", level: 2);

            header.DIV(actions =>
            {
                actions.Css(css =>
                {
                    css.Display.Flex();
                    css.Gap.Rem(0.5);
                });

                actions.ZButton("Save", button =>
                {
                    button.Variant.Primary();
                    button.OnClick(SaveAsync);
                });

                actions.ZButton("Delete", button =>
                {
                    button.Variant.Danger();
                    button.OnClick(DeleteAsync);
                });
            });
        });

        card.DIV(customBody =>
        {
            customBody.Css(css =>
            {
                css.ContainerType.InlineSize();
                css.Padding.Rem(1);
            });

            customBody.ZTextField(field =>
            {
                field.Label("Name");
                field.Bind(_name);
            });
        });
    });
}
```

混用不创建额外 renderer boundary，也不降低 HMR、属性读取追踪、a11y 或 DevTools 能力。

### 7.3 稳定 PluginOutlet

LivePlugin 页面不是 `ComponentBase`。插件提供普通 C# composer，宿主稳定 `PluginOutlet` 调用它：

```csharp
public abstract class PluginPage : IAsyncDisposable
{
    protected virtual void Setup(PageContext context)
    {
    }

    public abstract void Compose(Ui ui);

    public virtual ValueTask DisposeAsync() => default;
}
```

宿主：

```csharp
public sealed class PluginOutlet : ComponentBase
{
    private PluginPageSession? _session;

    protected override void BuildRenderTree(
        RenderTreeBuilder builder)
    {
        var ui = new Ui(builder, this, _session);
        _session?.Page.Compose(ui);
    }
}
```

这样 Blazor 的 component metadata cache 只看到稳定宿主和 ZUI 类型，不直接缓存 collectible plugin page Type。

### 7.4 页面示例

```csharp
[ReactiveState]
public sealed partial class CustomerPageState
{
    [ReactiveProperty]
    private string _search = "";

    [ReactiveProperty]
    private CustomerId? _selected;
}

public sealed class CustomerPage : PluginPage
{
    private readonly CustomerPageState _state = new();
    private Resource<string, CustomerSummary[]> _customers = null!;

    private readonly ICustomerApplication _application;

    public CustomerPage(PluginContext context)
    {
        _application = context.Require<ICustomerApplication>();
    }

    protected override void Setup(PageContext context)
    {
        context.State.Attach(_state);
        context.HotState.Preserve(CustomerStateKeys.Page, _state);

        _customers = context.Resource(
            key: () => _state.Search,
            load: (search, cancellationToken) =>
                _application.SearchAsync(
                    search,
                    cancellationToken));
    }

    public override void Compose(Ui ui)
    {
        ui.ZStack(stack =>
        {
            stack.Gap.Medium();

            stack.ZTextField(field =>
            {
                field.Label("搜索客户");
                field.Bind(
                    get: () => _state.Search,
                    set: value => _state.Search = value);
            });

            stack.REACTIVE(
                CustomerRegions.Status,
                status =>
                {
                    if (_customers.IsLoading)
                    {
                        status.ZSpinner();
                    }
                    else
                    {
                        status.TEXT(
                            $"共 {_customers.Data?.Length ?? 0} 条");
                    }
                });

            stack.REACTIVE(
                CustomerRegions.Results,
                results =>
                {
                    foreach (
                        CustomerSummary customer
                        in _customers.Data ?? [])
                    {
                        results.CustomerRow(
                            customer,
                            key: customer.Id);
                    }
                });
        });
    }
}
```

### 7.5 插件内可复用 UI

LivePlugin 不定义新的 `ComponentBase`，使用组合函数或普通 C# view object：

```csharp
public static class CustomerViews
{
    public static void CUSTOMER_CARD(
        this Ui ui,
        CustomerSummary customer)
    {
        ui.ZCard(card =>
        {
            card.ZHeading(customer.Name, level: 3);
            card.TEXT(customer.Email);
        });
    }
}
```

### 7.6 Vue 式应用扩展面在 C# 中的对应设计

#### Component/View registration

稳定 ZUI 组件由 framework/HostPlugin 注册：

```csharp
context.Components.Add<ZButton>();
```

LivePlugin 注册可组合 view factory，而不是新的 Blazor `ComponentBase`：

```csharp
context.Views.Add<CustomerSummary, CustomerCardView>(
    CrmViews.CustomerCard);
```

#### Directive 对应 Typed Behavior/Attachment

```csharp
public interface IElementBehavior<TOptions>
{
    ValueTask MountedAsync(
        ElementBehaviorContext context,
        TOptions options);

    ValueTask UpdatedAsync(
        ElementBehaviorContext context,
        TOptions previous,
        TOptions current);

    ValueTask UnmountedAsync(
        ElementBehaviorContext context);
}
```

注册：

```csharp
context.Behaviors.Add<AutoFocusBehavior, AutoFocusOptions>(
    CrmBehaviors.AutoFocus);
```

使用：

```csharp
field.Use(
    CrmBehaviors.AutoFocus,
    new AutoFocusOptions(SelectAll: true));
```

Behavior 的 browser attachment、event、observer 和 JS reference 全部归 region/page/Fiber EffectScope 所有。

实现基线（2026-08-28）：`Zui.Behaviors` 已提供 typed handle、渲染边界立即 JSON
序列化、same-origin module registry、owner lease，以及浏览器端 mount/update/dispose。
内置 AutoFocus、FocusTrap、EscapeKey 和 Portal 均由公开 `ElementBuilder.Behavior(...)`
使用。Portal 明确采用 Web Top Layer（`dialog.showModal` / Popover API），禁止用
`appendChild` 搬动 Blazor 管理的 DOM；真实 Chrome 验收已覆盖自动聚焦、`:modal`、
焦点圈定、按钮/Escape 关闭及卸载无残留。CSS/Behavior DOM 定位同时加入 session ID，
避免多个 `ZuiView` 使用相同 callsite/node ID 时互相命中。

#### Provide/Inject 对应 Typed Scope Capability

应用级：

```csharp
context.Provide<IClock>(clock);
```

子树级：

```csharp
ui.PROVIDE(
    ZuiScopes.Density,
    Density.Compact,
    content =>
    {
        content.CustomerTable(...);
    });
```

最近的 subtree provider 优先；没有 subtree provider 时回退 PageContext/PluginContext provider。Key 使用强类型 token，不使用易冲突字符串。

#### Global properties

不提供任意 `ui.Globals.SomeName`。公共全局能力必须声明为 typed Capability 或 typed configuration，防止多个插件向同一动态对象写入不可发现成员。

#### App config hooks

提供可归属的扩展：

```csharp
context.Errors.AddHandler(...);
context.Warnings.AddRule(...);
context.Performance.AddMarker(...);
context.Invariants.Add(...);
```

每项都属于插件 Effect，并在 reload 时撤销；不允许修改一个永久全局 callback。

## 8. 细粒度响应系统

### 8.1 普通 C# 对象是唯一业务状态表面

响应式语义主要参考 Svelte 的细粒度读取依赖，而不是 React 的 Hook/component rerender，也不采用 Vue/ref 风格的 `.Value` 容器。业务代码只读写普通 C# 属性：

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

CustomerState state = new();
state.Search = "Ada";
string query = state.Search;
```

Generator 为带 `[ReactiveProperty]` 的字段生成同名规范化普通属性（`_search` → `Search`），在 getter/setter 内接入依赖追踪和 transaction。手写属性也可通过受保护的 `Read`/`Write` 原语接入，但不得要求调用者使用 `Signal<T>.Value`。

普通 computed getter 可以直接组合响应属性；由于底层属性 getter 会记录读取，Region/Effect 仍能建立正确动态依赖。需要 memoization 的昂贵计算使用生成式 `[ReactiveComputed]`，对调用者仍表现为普通只读属性。

异步操作使用生命周期对象，但结果推荐落入普通状态属性；基础控制器即使暴露结果也命名为 `Data`/`Error`/`IsLoading`，不使用暗示响应 ref 的 `.Value`：

```csharp
public sealed class Resource<TKey, TValue>
{
    public TValue? Data { get; }
    public bool IsLoading { get; }
    public Exception? Error { get; }
    public void Refresh();
}
```

框架内部可以使用 `ReactiveCell<T>`、observer 和 version，但这些属于实现/诊断，不是业务 authoring API。

### 8.2 动态依赖

Computed、Effect、ReactiveRegion 和 CSS Binding 每次执行都重建依赖集合：

```text
old dependencies
  ↓
start tracking
  ↓
execute synchronously
  ↓
collect actual reads
  ↓
unsubscribe removed dependencies
  ↓
subscribe added dependencies
```

条件分支只订阅本次读取到的生成式响应属性对应的内部 cell。

### 8.3 调度阶段

```text
1. State transaction commit
2. Mark Computed dirty
3. Recompute eagerly requested Computed
4. Batch direct CSS bindings
5. Schedule affected ReactiveRegions
6. Blazor render batch
7. Run post-render Effects
```

事件 handler 默认自动进入 Transaction：

```csharp
context.Transaction(() =>
{
    _state.Search = "";
    _state.Selected = null;
    _state.Page = 1;
});
```

一次 transaction 只能产生一次区域 render/effect flush。

### 8.4 Async boundary

自动依赖追踪只覆盖同步读取。异步数据使用 `Resource`，其 key callback 同步追踪依赖：

```csharp
context.Resource(
    key: () => _state.Search,
    load: LoadCustomersAsync);
```

key 改变时：

- 取消旧请求；
- 启动新请求；
- 旧请求结果不得覆盖新 key；
- owner 卸载时取消；
- pending/error/value 作为可追踪状态。

### 8.5 Effect 与 teardown

```csharp
context.Effect(() =>
{
    if (_state.Selected is not CustomerId selected)
    {
        return Effect.None;
    }

    return _application.Watch(
        selected,
        customer => _customers.Refresh());
});
```

依赖变化时：

```text
dispose old effect
→ execute new effect
```

页面、region 或 Fiber 销毁时执行 teardown。

### 8.6 ReactiveRegion

`ReactiveRegion` 是稳定 ZUI/宿主 Component。它只订阅自己的 callback 真正读取的普通响应属性，并持有 plugin generation UI lease。

列表 region 中必须提供 key。缺少 key 由 analyzer 报错。

## 9. 运行时 CSS

### 9.1 完整公共 CSS DSL 合同

CSS DSL 不是仅覆盖组件库常用属性的简化样式对象，也不是内部 private API。目标是覆盖现代浏览器实际支持的完整 CSS 表达面，并为尚未进入生成元数据的新语法保留类型化和 raw 逃生口。

必须覆盖：

- 全部标准 CSS properties；
- vendor-prefixed property escape；
- global keywords；
- property-specific keywords；
- length、angle、time、resolution、frequency、flex、number、percentage 等单位族；
- colors、relative colors 和 color functions；
- gradients、images、filters、masks；
- transforms、transitions、animations；
- Grid、Flexbox、Multicol、Subgrid；
- logical properties；
- typography、font features、writing modes；
- scroll、snap、overscroll；
- containment、container queries、style queries；
- media、supports、layer、scope 等 at-rules；
- pseudo-class、pseudo-element；
- descendant、child、sibling、attribute 和 arbitrary selector；
- CSS custom properties；
- `var()`、`calc()`、`min()`、`max()`、`clamp()`；
- environment values；
- view transitions；
- anchor positioning；
- SVG presentation properties；
- typed raw property/value/selector/at-rule escape。

公共 API 示例：

```csharp
element.Css(css =>
{
    css.Display.Grid();
    css.GridTemplateColumns.Set("repeat(auto-fit, minmax(16rem, 1fr))");
    css.Gap.Rem(1);
    css.Color.Token(ZuiColors.Text);
    css.BackgroundColor.OkLch(0.98, 0.01, 250);
    css.Width.Clamp(
        CssLength.Rem(18),
        CssLength.Vw(60),
        CssLength.Rem(72));

    css.CustomProperty(
        CustomerCss.Accent,
        _accentColor);

    css.Hover(hover =>
    {
        hover.Transform.TranslateY.Px(-2);
    });

    css.Selector(
        CssSelector.Child("[data-state='selected']"),
        selected =>
        {
            selected.FontWeight.Set(700);
        });

    css.Container(
        ContainerQuery.MinWidth(CssLength.Rem(42)),
        wide =>
        {
            wide.GridTemplateColumns.Set("2fr 1fr");
        });
});
```

生成来源应是可版本化 CSS metadata catalog，而不是手写数百个 property：

```text
CSS metadata snapshot
  → normalize properties/values/units/docs/compatibility
  → source generator
  → typed accessors
  → compile-time parity tests
```

生成器落后于浏览器新语法时，用户仍可：

```csharp
css.Property(
    CssPropertyName.Unsafe("new-property"),
    CssValue.Raw("new-value"));

css.Selector(
    CssSelector.Raw("&:future-pseudo(...)"),
    future =>
    {
        future.Property(...);
    });
```

Raw API 必须显式带 `Raw`/`Unsafe` 名称，便于 analyzer、DevTools 和 AI 标记类型系统之外的表达。

### 9.2 API

```csharp
panel.Css(style =>
{
    style.Display.Flex();
    style.Width.Px(() => _state.PanelWidth);
    style.Opacity.Set(() => _state.Opacity);
    style.Padding.Px(_state.Compact ? 8 : 16);

    style.Hover(hover =>
    {
        hover.Transform.Scale(1.03);
        hover.Background.Primary();
    });
});
```

### 9.3 结构和值分离

```csharp
style.Width.Px(() => _state.PanelWidth);
style.Opacity.Set(() => _state.Opacity);
```

结构模板：

```css
.z-a1b2c3 {
    width: calc(var(--z-a1b2c3-0) * 1px);
    opacity: var(--z-a1b2c3-1);
}
```

实例值：

```html
<div
  class="z-a1b2c3"
  style="--z-a1b2c3-0:320;--z-a1b2c3-1:0.8">
</div>
```

动态值不进入 class hash。值变化不得创建新 class/rule/cache entry。

### 9.4 两种响应方式

Render-driven：

```csharp
style.Width.Px(_state.PanelWidth);
```

普通属性变化后 region/page 重组，Blazor 更新变量属性。

Direct binding：

```csharp
style.Width.Px(() => _state.PanelWidth);
```

表达式在同步执行时记录读取的普通响应属性；属性变化直接进入 CSS binding batch，通过 browser bridge 更新 custom property，不重组页面。业务 API 仍然没有 `Signal<T>` 或 `.Value`。

### 9.5 主题

主题值使用根 CSS variables：

```css
.z-button-primary {
    color: var(--z-color-on-primary);
    background: var(--z-color-primary);
}
```

切换主题只更新 theme provider variables，不生成新的组件 class。

### 9.6 高频效果

60 Hz pointer、scroll 和 animation 不通过 Interactive Server circuit 往返。业务作者用 C# 配置浏览器侧执行：

```csharp
panel.Animate(animation =>
{
    animation.Transform.TranslateX.From(0).To(120);
    animation.Duration.Milliseconds(280);
    animation.Easing.Standard();
});
```

后续提供只存在于浏览器的生成式 `BrowserState` 普通属性，可绑定 CSS variable 而不把每帧值上传服务器；业务表面仍不暴露 `.Value` 容器。

### 9.7 CSS Registry

```text
Style builder
  → canonical instruction tree
  → structural signature
  → deterministic hash
  → collision check
  → CSS rule bucket
  → SSR/request registry
  → browser document registry
```

每条规则有 owner：

```text
PluginEntryId
PluginGeneration
PageType
StyleCallsite
StructureVariant
```

### 9.8 CSS HMR

```text
Metadata update / plugin generation change
  → invalidate affected templates
  → compose new template
  → insert new rule bucket
  → switch element class/variables
  → wait browser/render acknowledgement
  → remove old rule bucket
```

必须避免先删旧规则造成 FOUC。

### 9.9 CSP

Fast mode：

- variables 使用 inline style；
- rule 数量稳定；
- 需要允许 style attribute。

Strict mode：

- 元素使用 `data-zui-style`；
- CSSOM 写实例变量 rule；
- 不依赖 inline style；
- 规则数量更多。

同一 C# API 支持两种部署策略。

### 9.10 CSS Cascade 与覆盖顺序

组件库、应用和用户 instance style 使用明确 cascade layer：

```css
@layer
    zui.reset,
    zui.tokens,
    zui.base,
    zui.components,
    zui.utilities,
    zui.instance,
    zui.user;
```

优先级合同：

```text
browser defaults
→ reset
→ theme tokens
→ base element defaults
→ component base/variant
→ utilities
→ per-instance Css DSL
→ explicit user override layer
```

组件内部不得使用无法覆盖的任意 `!important`。只有可访问性、安全或浏览器互操作所需规则可以由专门 policy 使用 `important`，并须在 DevTools 中解释来源。

### 9.11 组件库必须自举于公开 DSL

ZUI 组件库的实现只能使用业务用户也能调用的公开能力：

```text
typed DOM primitives
full CSS DSL
theme tokens
ReactiveState/Computed/Effect/Resource
Behavior/Attachment
event/a11y/form primitives
```

禁止组件库依赖：

- 私有 CSS compiler 语法；
- 用户无法创建的特殊 RenderTree frame；
- 未公开的 theme token 注入；
- 只有内置组件可用的 selector/at-rule；
- 绕过 owner/effect 的 JS attachment；
- 无法被 DevTools/MCP 检查的隐藏 style path。

组件实现概念示例：

```csharp
public static void ZButton(
    this Ui ui,
    string text,
    Action<ZButtonBuilder>? configure = null)
{
    ui.BUTTON(button =>
    {
        button.Attributes.Type("button");
        button.Css(css =>
        {
            ButtonStyles.ApplyBase(css);
        });

        var builder = new ZButtonBuilder(button);
        configure?.Invoke(builder);
        button.TEXT(text);
    });
}
```

高层组件是公开 DSL 的可复用组合，不是另一套 renderer。

### 9.12 Component Parts 与实例覆盖

简单单根组件提供：

```csharp
button.Css(css =>
{
    css.MinWidth.Rem(12);
});
```

复合组件提供 typed parts：

```csharp
ui.ZCard(card =>
{
    card.Parts.Header.Css(css =>
    {
        css.BackgroundColor.Token(ZuiColors.SurfaceRaised);
    });

    card.Parts.Body.Attributes.AriaLabel("Customer detail");

    card.Parts.Footer.Use(
        CustomerBehaviors.StickyActions,
        new StickyActionsOptions());
});
```

每个 part 可携带：

- `Css` factory；
- typed HTML/ARIA/data attributes；
- class token；
- Behavior/Attachment；
- ref/element handle；
- event handler；
- source/owner metadata。

Parts 不把组件内部 DOM 结构永久冻结为公共 ABI。每个 part 有稳定 logical ID；组件版本变更时按 logical ID 保持覆盖，具体内部 tag 可以调整。

### 9.13 静态组件样式与运行时样式共用一个 Program

组件库固定样式：

```text
CSS DSL
→ build-time CssProgram
→ precompiled deterministic stylesheet
```

用户和响应式实例样式：

```text
CSS DSL
→ runtime CssProgram
→ structural template + dynamic slots
```

二者共享：

- property/value types；
- canonical serializer；
- selector/at-rule model；
- theme tokens；
- source ownership；
- DevTools inspector；
- compatibility diagnostics。

不能维护“组件库一套静态 CSS API、用户另一套运行时 CSS API”。

## 10. 全栈页面模型

### 10.1 Page Loader

```csharp
public static PageLoader<CustomerPageData> Loader =>
    PageLoader.Create(async context =>
    {
        return await context.Services
            .Require<ICustomerApplication>()
            .LoadPageAsync(
                context.Route.Get(CrmRoutes.CustomerId),
                context.CancellationToken);
    });
```

Loader：

- 默认只在服务端运行；
- 可阻塞 SSR 或作为后台 Resource；
- 有 route/params/search/cookies/headers；
- 支持 redirect/error；
- 结果为稳定 contract DTO；
- 可生成 ETag/cache key；
- 不读取一次性 action state。

### 10.2 Page Action

```csharp
public static PageAction<CreateCustomerCommand, CustomerId>
    CreateCustomer =>
        PageAction.Create(async (command, context) =>
        {
            return await context.Services
                .Require<ICustomerApplication>()
                .CreateAsync(
                    command,
                    context.CancellationToken);
        });
```

Action：

- 允许副作用；
- 服务端执行；
- 支持 validation、redirect、failure；
- Interactive Server 可直接调用；
- 无 circuit 时可通过普通 POST progressive fallback；
- WebView 可由 generator 生成 HTTP/IPC proxy。

实现基线（2026-08-28）：`PageLoader<T>` / `PageAction<TCommand,TResult>` 已提供 blocking/
background load mode、timeout/cancellation、ETag、local redirect、结构化 error、validation、
conflict、idempotency key 和 source-generated JSON gateway。`PermissionId`、permission/navigation
contribution 与 claims authorization 共用同一 snapshot；PluginOutlet 和 API Gateway 都在取得
generation lease 前授权，认证状态变化会重新评估当前页面。普通 C# Interactive Server action
和 progressive POST 使用同一 `PageAction`，表单事件默认阻止浏览器重复提交但可显式关闭。

### 10.3 Plugin API Gateway

稳定 endpoint：

```text
/api/plugins/{pluginId}/{**route}
```

插件注册 typed handler，Gateway 从当前 atomic registry snapshot 选择 generation，并获取 request lease。LivePlugin 不直接把 plugin Delegate 永久注册进 ASP.NET EndpointDataSource。

## 11. 插件 Context、Capability、Fiber 与 Effect

### 11.1 Typed Capability

```csharp
context.Provide<ICustomerApplication>(service);

ICustomerApplication application =
    context.Require<ICustomerApplication>();

IApprovalService? approval =
    context.Get<IApprovalService>();
```

硬依赖 provider 缺失时 Fiber 进入 Pending。provider 被替换时，消费者按 required dependency closure 重新加载。

### 11.2 Fiber 状态

```text
PENDING
  ↓
STAGING
  ↓
LOADING
  ↓
ACTIVE
  ↓
QUIESCING
  ↓
UNLOADING
  ↓
DISPOSED

LOADING/STAGING → FAILED
ACTIVE/PROBATION → ROLLED_BACK
```

### 11.3 EffectScope

所有注册自动绑定当前 Fiber owner：

```csharp
context.Pages.Add(...);
context.Navigation.Add(...);
context.Events.On(...);
context.Views.Add(...);
context.Behaviors.Add(...);
context.Css.Register(...);
context.Jobs.Schedule(...);
context.Api.Add(...);
context.Provide(...);
context.Observations.Add(...);
context.Actions.Add(...);
context.Inspectors.Add(...);
context.Timeline.Add(...);
context.Commands.Add(...);
```

资源卸载默认严格反向、顺序 await。需要并行释放必须显式声明 parallel effect group。

### 11.4 Stable Entry ID 与 Profile

```json
{
  "id": "crm-main",
  "plugin": "z.crm",
  "version": "1.0.0",
  "enabled": true,
  "config": {
    "pageSize": 50
  }
}
```

区分：

- package/plugin ID；
- runtime entry ID；
- package version；
- generation；
- realm。

配置层建议：

```text
base bundle
→ application bundle
→ environment profile
→ local development patch
→ command-line overlay
```

候选配置完整验证成功后才替换 last-known-good composition。

## 12. 插件能力等级

### 12.1 LivePlugin

默认推荐，允许：

- `PluginPage` composer；
- 共享 ZUI 组件；
- typed capability services；
- runtime CSS；
- events；
- commands；
- navigation；
- permissions；
- jobs；
- stable API Gateway handler；
- configuration；
- HotState；
- static assets。
- AI observation/action；
- DevTools inspector/timeline/command；
- 开发期反射对象的 generation-scoped 暴露。
- typed view/behavior/attachment；
- subtree provide/inject scope。

禁止：

- 声明插件自己的 `ComponentBase`；
- 修改 root `IServiceCollection`；
- 添加 middleware/MVC controller；
- 写宿主全局静态 cache；
- 无 owner thread/timer/task；
- 泄漏 plugin Type 到 Default ALC 全局缓存；
- 将数据库 schema 变化当作普通热换。

目标：collectible ALC generation swap。

### 12.2 HostPlugin

允许：

- 自定义 Blazor component；
- ASP.NET middleware/controller/endpoint；
- authentication handler；
- root DI；
- 自定义 EF model/DbContext；
- logging provider；
- native library；
- render mode 扩展。

结构变化采用 Host Generation Restart，不承诺进程内 ALC 热卸载。

## 13. 热重载架构

### 13.1 L0：响应式数据

```text
ordinary reactive property write
→ transaction commit
→ computed dirty
→ CSS binding / region update
```

不属于代码 reload。

### 13.2 L1：Metadata Hot Reload

适用于：

- 方法体；
- lambda；
- Compose；
- CSS factory；
- service 实现逻辑；
- event handler。

框架注册 `MetadataUpdateHandler`：

```csharp
#if DEBUG
[assembly: MetadataUpdateHandler(
    typeof(BlazorHyperMetadataUpdateHandler))]
#endif
```

处理：

- 清理 updated type 关联的 component descriptor；
- 清理 CSS template；
- 重建 updated type 定义的 Computed/Effect；
- 通知 active PluginOutlet/ReactiveRegion；
- 保留普通响应状态对象、属性值和 service instance。

### 13.3 L2：LivePlugin Generation Swap

```text
file change / explicit reload
  → incremental plugin build
  → immutable stage directory
  → new collectible ALC
  → manifest/config/contracts validation
  → resolve affected dependency closure
  → create staged capabilities/fibers
  → run activation and probation
  → capture old HotState
  → atomic registry swap
  → active outlets switch PageSession
  → restore HotState
  → wait UI/API/job/JS leases
  → dispose old effects
  → ALC.Unload
  → WeakReference audit
```

Independent plugins保持同一实例。

### 13.4 L3：Composition HMR

配置按 stable Entry ID diff：

- add；
- remove；
- enable；
- disable；
- reconfigure；
- provider replacement；
- dependency closure restart。

无效配置不得污染 current tree。

### 13.5 L4：Host Generation Restart

适用于：

- kernel ABI；
- root DI；
- middleware；
- shared stable component ABI；
- HostPlugin topology；
- TFM/runtime 变化。

流程：

```text
browser/session checkpoint
→ start host generation B
→ health/probation
→ switch new traffic
→ browser reconnect/restore
→ host A drain
→ host A exit
```

### 13.6 HotState

默认只保存显式标注的普通状态属性：

```csharp
[ReactiveState]
public sealed partial class CustomerPageState
{
    [HotState]
    [ReactiveProperty]
    private string _search = "";

    [TransientState]
    [ReactiveProperty]
    private bool _tooltipOpen;
}
```

不保存：

- Computed cache；
- Effect delegate；
- Resource result；
- service instance；
- PluginContext；
- Type/Assembly；
- Stream/DbConnection；
- JS object reference；
- CancellationTokenSource；
- Timer/Task；
- 任意旧 generation 实现对象图。

字段重命名和类型变化需要 alias/migration：

```csharp
[HotState]
[PreviousStateName("_search")]
[ReactiveProperty]
private string _query = "";
```

### 13.7 Generation Lease

old generation 只有在以下 lease 全部归零后才能卸载：

- UI session；
- render/event batch；
- API request；
- background job；
- JS callback；
- streaming response；
- effect/resource。

慢 circuit 超时后应收到强制刷新/重连通知，不能无限阻塞 generation retirement。

## 14. 多节点 Near Cache 与 Generation 协调

### 14.1 两个状态平面

本地响应平面：

```text
Reactive property / Computed / Effect / Region / CSS Binding
```

分布式一致性平面：

```text
Source of truth / Near Cache / Invalidation / Epoch / Event Log
```

唯一桥接：

```text
Cluster cache entry changed
→ local reactive property/Resource invalidated
```

禁止让每个 UI 响应属性写 Redis。

实现落点：`ZFramework.Cluster` 提供 transport-neutral Near Cache 与 fenced generation
coordinator；`ZFramework.Redis` 使用 StackExchange.Redis 3.1 的 Hash、Lua、Pub/Sub、Stream
和 active-pointer CAS。内存后端覆盖所有一致性状态机测试；Redis 集成测试通过
`BLAZORHYPER_REDIS_TEST` 显式连接真实实例，缺少外部 Redis 时不会伪造数据。

### 14.2 ClusterLocalMap

```csharp
var summaries = context.ClusterMaps.Create(
    CrmMaps.CustomerSummaries,
    options =>
    {
        options.Sync.Invalidate();
        options.Reconnect.ReplayOrClear();
        options.Capacity.Set(10_000);
        options.TimeToLive.Set(
            TimeSpan.FromMinutes(5));
        options.CacheMiss.Disabled();
    });
```

默认：

- `INVALIDATE`；
- reconnect `ReplayOrClear`；
- bounded capacity；
- explicit TTL；
- 不缓存 miss，除非明确选择短 TTL negative cache。

### 14.3 同步策略

| 数据 | 建议策略 |
|---|---|
| Theme/config 小型 immutable snapshot | UPDATE + version |
| Plugin generation pointer | UPDATE/INVALIDATE + epoch |
| Route/navigation snapshot | generation invalidation |
| Permission/revocation | INVALIDATE + authoritative reread |
| Query result | INVALIDATE |
| 小型 reference dictionary | UPDATE |
| Runtime CSS template | deterministic local，无需 Redis |
| UI 响应属性 | local only |

### 14.4 断线恢复

```text
Pub/Sub
  → low-latency notification

Redis Stream
  → durable invalidation replay

active pointer
  → final reconciliation
```

断线时间超过 Stream 保留窗口：

- clear local namespace；
- reread active generation/config；
- rebuild local snapshot。

### 14.5 多节点 Generation 发布

```text
1. write candidate generation
2. publish PREPARE(epoch, generation, hash)
3. nodes stage and validate
4. nodes report READY
5. coordinator CAS active pointer
6. publish COMMIT
7. nodes atomic swap
8. drain old generation
9. publish RETIRED
```

所有事件带单调 epoch/fencing token，旧 coordinator 不能覆盖新 generation。

## 15. Web Asset Graph

```csharp
public sealed record WebAssetEntry(
    PluginEntryId Owner,
    string Id,
    Uri Url,
    ContentHash Revision,
    WebAssetKind Kind,
    IReadOnlyList<string> Dependencies,
    bool Immediate);
```

管理：

- runtime CSS bucket；
- plugin JavaScript module；
- image/font/SVG；
- source map；
- WebView resource。

URL：

```text
/plugins/{entry-id}/{generation}/assets/{asset}?rev={hash}
```

HMR：

```text
asset rebuild
→ content rehash
→ graph revision change
→ SSE/Blazor notification
→ browser preloads new asset
→ swap plugin/asset effects
→ remove old owned assets
```

## 16. Source Generator 与 Analyzer

### 16.1 Generator

生成：

- plugin manifest；
- plugin catalog；
- stable plugin/entry IDs；
- route patterns 和 URI builders；
- permission descriptors；
- HotState keys 和 codecs；
- state alias/migration map；
- component parameter builders；
- typed HTML/SVG elements and attributes；
- complete CSS property/value/unit/function accessors；
- CSS metadata catalog version and compatibility annotations；
- theme token accessors；
- Page Loader/Action descriptors；
- API Gateway contract/proxy；
- serialization context；
- trimming metadata；
- effective diagnostics catalog。

实现基线（2026-08-28）：`ZFramework.Generators` 已从 assembly-level typed attributes
生成 `ZFramework.Generated.PluginManifestCatalog`。定义、入口 `Type`、依赖、提供/需要的
Capability 均为强类型或受约束值；生成物包含不依赖绝对路径的全源码 SHA-256 指纹，
并在已知 package content hash 后才 materialize `PluginManifest`。Capability contract 若
声明在 collectible plugin assembly 内会在编译期失败。Generator NuGet 已验收标准
`analyzers/dotnet/cs` 内容，CLI 模板默认启用。

不负责：

- 重写任意业务方法体；
- 隐藏复杂控制流；
- 自动推断数据库 migration；
- 把不安全插件改造成可卸载插件。

### 16.2 Analyzer

首批诊断：

```text
ZUI1001 Public ZUI component name must start with Z
ZUI1002 Z prefix is reserved for the shared ZUI component library
ZUI1003 DOM primitive must use its exact uppercase tag name
ZUI1004 Component exposes an ambiguous unprefixed alias
ZRX1001 Computed calculation writes reactive state
ZRX1002 Async dependency read is not tracked
ZRX1003 Effect has no owner or teardown
ZUI1101 Repeated UI node requires an explicit key
ZUI1102 Multiple UI nodes share an ambiguous callsite
ZUI1201 Runtime CSS callsite exceeded structural variant limit
ZUI1202 Raw/Unsafe CSS expression bypasses typed catalog
ZUI1203 Component implementation uses a private style path unavailable to users
ZUI1204 Component part ID is unstable or duplicated
ZUI1205 Runtime and build-time CssProgram serialization differ
ZUI1206 Component layer uses !important without an approved policy
ZPL2001 LivePlugin declares mutable static state
ZPL2002 Background work is not owned by PluginContext
ZPL2003 LivePlugin declares ComponentBase
ZPL2004 Plugin Type escaped into stable global cache
ZPL2005 Plugin effect does not provide cleanup
ZPL2006 HotState type is not generation-safe
ZPL2007 Required capability is undeclared
ZPL2008 Plugin API handler captures root IServiceProvider
ZSEC3001 Sensitive field cannot be checkpointed
ZAI4001 Observation may expose sensitive data without a redaction policy
ZAI4002 Mutating action has no risk classification
ZAI4003 Agent action has no timeout or cancellation path
ZAI4004 Inspector state editor bypasses transaction ownership
ZAI4005 Reflection Type or object handle escaped its generation
ZAI4006 Production profile references Dev Reflection capability
```

实现基线（2026-08-28）：首批 `ZFramework.Analyzers` 已把 `ZUI1001`、`ZUI1002`、
`ZRX1001`、`ZPL2001`、`ZPL2003` 落为 error 级 Roslyn 诊断。仓库通过
`Directory.Build.props` 全局启用；`z plugin new` 会生成 `LivePlugin` 等级和
`CompilerVisibleProperty`，并同时引用 analyzer。验收既覆盖内存 Compilation，也覆盖
真实 CLI 生成项目：普通插件可构建，加入 mutable static 后 MSBuild 必须以
`ZPL2001` 失败。Analyzer 与 reactive generator NuGet 包均把 DLL 放在
`analyzers/dotnet/cs`，而不是生成无内容包。

## 17. 安全与信任边界

### 17.1 插件信任

进程内插件是受信任代码。ALC 是依赖隔离和生命周期边界，不是安全沙箱。

v1 支持：

- 第一方插件；
- 签名合作方插件；
- 明确授权的内部插件。

不可信插件必须使用：

- 独立进程；
- 容器；
- iframe/远程页面；
- 受限声明协议。

### 17.2 包验证

验证：

- package signature；
- signer trust；
- SHA-256；
- Host API range；
- TFM/runtime；
- dependency graph；
- duplicate path；
- zip path traversal；
- native library policy；
- static asset MIME；
- migration plan；
- generated manifest freshness。

实现安全基线（2026-08-28）：ECDSA-P256-SHA256 不再只签被 manifest 排除的目录
`ContentHash`；签名哈希覆盖 schema、algorithm、signer、插件 ID/版本、Host API、入口、
grade、排序后的依赖/Capability、内容哈希和 generated source hash。验收会在保持目录字节
不变的情况下篡改 `EntryType`，并要求生产验证失败，防止“内容签名有效但 manifest 被
替换”的元数据重定向攻击。

`z plugin pack` 现从生成 catalog 创建 manifest，在无锁临时阶段目录完成 hash、可选
P-256 签名、production policy 自验证和固定 ZIP timestamp 打包；不会把私钥写入包或日志。
`z plugin verify` 同时支持目录/归档，校验 generated source freshness、Host API、内容、
签名与 signer trust。真实脚手架验收覆盖私钥签包、公钥解包验签，以及两次 unsigned pack
归档 SHA-256 完全一致。

### 17.3 HotState 安全

不得 checkpoint：

- password；
- access/refresh token；
- private key；
- credential；
- file handle；
- browser native handle；
- 未授权业务数据。

开发浏览器 checkpoint 使用 session scope，且应支持插件/字段级 opt-out。

### 17.4 AI、MCP 与反射安全

- MCP read 和 action 权限独立于普通 UI 登录权限声明；
- HTTP MCP 使用明确 audience/scopes，不接受 token passthrough；
- resource/tool 列表可按调用者权限裁剪；
- Observation 输出默认 redaction；
- mutating action 进入审计和 timeline；
- 任意反射调用仅在 Development + 显式开关下存在；
- production build/startup 发现 Dev Reflection capability 时失败；
- remote reflection invoke 默认永远关闭；
- reflection object handle 有 TTL、owner 和 generation；
- snapshot/reproduction bundle 默认移除 credential、token、password、connection string 和用户隐私字段；
- 浏览器 bridge 不默认提供任意脚本执行。

## 18. AI、MCP、DevTools 与开发期反射控制面

### 18.1 先定义内部控制面，再适配 MCP

内部公共模型：

```csharp
public interface IObservationRegistry
{
    ObservationRegistration Add<TRequest, TResponse>(
        ObservationDescriptor<TRequest, TResponse> descriptor,
        Func<TRequest, ObservationContext, ValueTask<TResponse>> read);
}

public interface IActionRegistry
{
    ActionRegistration Add<TRequest, TResponse>(
        ActionDescriptor<TRequest, TResponse> descriptor,
        Func<TRequest, ActionContext, ValueTask<TResponse>> execute);
}

public interface IInspectorRegistry
{
    InspectorRegistration Add(InspectorDescriptor descriptor);
}

public interface ITimelineRegistry
{
    TimelineLayerRegistration Add(TimelineLayerDescriptor descriptor);
}

public interface ICommandRegistry
{
    CommandRegistration Add(CommandDescriptor descriptor);
}
```

所有 registration：

- 有 Plugin/Fiber owner；
- 是 reversible effect；
- generation swap 时原子替换；
- 有 stable ID；
- 有版本；
- 有权限和数据分类；
- 有大小预算和分页；
- 有 cancellation/timeout；
- 有审计；
- 不把 plugin Type 暴露为 wire contract。

适配：

```text
Observation
  → MCP Resource 或 read-only Tool
  → DevTools inspector data source
  → Test assertion source

Action
  → MCP Tool
  → DevTools command
  → CLI command

Inspector
  → DevTools tree/state pane
  → MCP hierarchical resources

Timeline
  → DevTools timeline
  → MCP resource/subscription

Command
  → DevTools command palette
  → MCP Prompt/Tool
  → CLI
```

### 18.2 MCP Server 形态

开发态支持：

```text
STDIO
  local process only
  credentials from environment/local host
  适合 Rider/Codex/CLI

HTTP
  loopback by default
  explicit TLS
  OAuth/scoped tokens when remote access enabled
  per-request identity and role
```

生产默认：

- 不启动 MCP；
- 可选只读诊断 MCP；
- 不发布 Dev Reflection；
- mutating tools 需要独立 scope 和部署策略；
- HTTP token 必须校验 audience；
- 禁止 token passthrough；
- 返回数据经过生产 redaction policy。

### 18.3 MCP Resources

建议 URI：

```text
blazorhyper://system/summary
blazorhyper://system/generations
blazorhyper://plugins
blazorhyper://plugins/{entryId}
blazorhyper://plugins/{entryId}/fibers
blazorhyper://plugins/{entryId}/effects
blazorhyper://plugins/{entryId}/leases
blazorhyper://capabilities
blazorhyper://routes
blazorhyper://actions
blazorhyper://permissions
blazorhyper://reactive/pages/{pageSessionId}
blazorhyper://reactive/regions/{regionId}
blazorhyper://css/templates
blazorhyper://css/owners/{entryId}
blazorhyper://assets/graph
blazorhyper://cache/namespaces
blazorhyper://cache/{namespace}
blazorhyper://circuits
blazorhyper://jobs
blazorhyper://timeline
blazorhyper://diagnostics/{snapshotId}
```

每个 snapshot response 包含：

```csharp
public sealed record ObservationEnvelope<T>(
    T Data,
    HostGeneration HostGeneration,
    IReadOnlyDictionary<PluginEntryId, PluginGeneration> PluginGenerations,
    long ClusterEpoch,
    DateTimeOffset CapturedAt,
    bool Truncated,
    string? NextCursor,
    RedactionSummary Redaction);
```

列表资源支持：

- cursor pagination；
- stable ordering；
- filter；
- field projection；
- maximum depth；
- response byte budget；
- TTL/cache scope；
- generation/epoch conditional read。

### 18.4 MCP Tools

只读工具：

```text
system_get_summary
plugin_list
plugin_get
plugin_explain_pending
plugin_get_dependency_closure
plugin_get_effects
plugin_get_leases
reload_explain_last
reactive_get_graph
reactive_explain_update
css_get_template
css_explain_class
css_get_bindings
css_get_cascade
css_get_component_parts
css_explain_override
route_match
cache_get_stats
cache_explain_staleness
circuit_list
job_list
timeline_query
diagnostic_capture
diagnostic_compare
source_locate
```

受控变更工具：

```text
plugin_reload
plugin_enable
plugin_disable
plugin_rollback
cache_invalidate
resource_refresh
reactive_set_state
effect_restart
job_cancel
browser_refresh
host_prepare_generation
host_commit_generation
```

每个 mutating tool 声明：

```csharp
public enum ActionRisk
{
    ReadOnly,
    Reversible,
    Stateful,
    Destructive,
    ArbitraryCodeExecution
}
```

以及：

- required scopes；
- whether user approval is required；
- idempotency key support；
- dry-run support；
- timeout；
- rollback descriptor；
- affected plugin/generation；
- audit category。

### 18.5 MCP Prompts

用户可选择的诊断模板：

```text
diagnose-plugin-pending
diagnose-reload-leak
diagnose-reactive-loop
diagnose-css-growth
diagnose-stale-cache
diagnose-slow-render
diagnose-circuit-disconnect
prepare-reproduction-bundle
review-plugin-unloadability
review-plugin-security
```

Prompt 只编排公开 Observation/Action，不携带秘密，也不绕过权限。

### 18.6 Vue DevTools 式 Inspector

Inspector 是 transport-neutral tree：

```csharp
public sealed record InspectorNode(
    string Id,
    string Label,
    string? Icon,
    IReadOnlyList<InspectorTag> Tags,
    bool HasChildren,
    SourceLocation? Source);
```

内置 inspector：

```text
Applications
Pages and Routes
Plugin Entries
Fiber Tree
Capability Graph
Reactive Page/Region Tree
Reactive Object/Property/Computed/Effect Tree
Runtime CSS Owners/Templates/Bindings
DOM Primitive / ZUI Component / Application Component boundaries
Component Parts and per-instance overrides
CSS Cascade Layers and winning declaration
Asset Graph
Near Cache Namespaces
Circuits and Page Sessions
Jobs and Resources
Permissions and Navigation
```

选中节点后显示结构化 state，并按字段声明：

```text
editable: false/true
sensitive: false/true
volatile: false/true
source: file/line/member
owner: plugin/generation/fiber
```

开发态允许受控编辑普通响应属性、配置和 cache entry；生产 inspector 默认只读。

### 18.7 Timeline Layers

内置 layer：

```text
Plugin lifecycle
Generation stage/swap/rollback/retire
Capability provide/remove/resolve
Reactive transaction
Computed recompute
Region render
Effect run/teardown
Resource request/cancel/complete
CSS template/binding update
Blazor render batch
Circuit connect/disconnect/reconnect
API request/action
Cache hit/miss/invalidate/replay/clear
Job start/progress/complete/cancel
MCP observation/action
Dev Reflection invocation
```

事件带 correlation：

```text
TraceId
SpanId
HostGeneration
PluginGeneration
FiberId
PageSessionId
ReactiveTransactionId
ReloadOperationId
```

### 18.8 Browser Diagnostic Bridge

开发输出可带：

```html
data-zui-node
data-zui-region
data-zui-plugin
data-zui-generation
data-zui-style
data-zui-source
```

Browser bridge 可受控采集：

- DOM tree 摘要；
- selected element attributes；
- computed style；
- bounding box；
- focus/active element；
- console errors/warnings；
- failed network requests；
- resource timing；
- long tasks；
- layout shift；
- Blazor connection state；
- runtime CSS stylesheet/rule presence。

MCP 只通过明确 Observation 读取这些数据，不直接暴露任意 `eval`。需要任意浏览器脚本时，由单独的本地开发 browser tool/Dev Reflection policy 控制。

### 18.9 Open in Rider 与源码定位

Generator 为页面、region、CSS callsite、action、effect 和 route 保存开发态 source location：

```text
relative project path
line
column
symbol ID
document checksum
```

DevTools command：

```text
Open source
Copy symbol ID
Find owner plugin
Show reload history
Show reactive dependencies
Show generated code
```

绝对路径不进入生产 manifest、telemetry 或远端 MCP response。

### 18.10 正式 Agent Action

推荐写法：

```csharp
context.Actions.Add(
    new ActionDescriptor<ReindexCustomersRequest, ReindexCustomersResult>(
        id: CrmAgentActions.ReindexCustomers,
        title: "Reindex CRM customers",
        risk: ActionRisk.Stateful,
        requiredPermission: CrmPermissions.Maintain),
    async (request, actionContext) =>
    {
        return await indexer.ReindexAsync(
            request,
            actionContext.CancellationToken);
    });
```

Source Generator 可从显式 attribute 生成 descriptor/invoker/schema：

```csharp
[AgentAction(
    Id = "z.crm/reindex-customers",
    Risk = ActionRisk.Stateful)]
[RequirePermission<CrmPermissions.Maintain>]
public ValueTask<ReindexCustomersResult> ReindexCustomersAsync(
    ReindexCustomersRequest request,
    CancellationToken cancellationToken);
```

正式 Action 的优点：

- schema 稳定；
- 可发现；
- 文档明确；
- 权限明确；
- 可测试；
- 可 mock；
- 可审计；
- reload 时 owner 自动撤销；
- 不需要反射猜测重载和参数。

### 18.11 开发期任意反射调用

任意方法调用是明确需要的开发期能力，不限制为 `[AgentAction]`。它属于独立 Dev Reflection Plane，不属于生产 Agent Action catalog。

启用：

```powershell
z dev --reflection invoke
```

支持：

- 枚举所有已加载 assembly/ALC/generation；
- 枚举 namespace/type/member；
- public/non-public；
- static/instance；
- inherited/declared-only；
- constructor；
- generic method；
- overload 精确选择；
- 读取/写入 field/property；
- 调用任意 method；
- `Task` / `ValueTask` await；
- `IAsyncEnumerable<T>` 分页/流式读取；
- ref/out 参数返回；
- exception/inner exception/stack evidence；
- cancellation/timeout；
- 返回值对象句柄。

建议的 MCP/CLI 工具：

```text
dev_reflect_list_assemblies
dev_reflect_list_types
dev_reflect_get_type
dev_reflect_list_members
dev_reflect_get_object
dev_reflect_create_instance
dev_reflect_invoke
dev_reflect_get_field
dev_reflect_set_field
dev_reflect_get_property
dev_reflect_set_property
dev_reflect_release_handle
```

调用定位必须完整明确：

```csharp
public sealed record ReflectionMethodLocator(
    string AssemblyName,
    Guid ModuleVersionId,
    string TypeName,
    string MethodName,
    IReadOnlyList<string> GenericTypeArguments,
    IReadOnlyList<string> ParameterTypeNames,
    ReflectionBindingFlags BindingFlags,
    PluginGeneration? Generation);
```

实例通过 generation-scoped object handle：

```csharp
public sealed record DevObjectHandle(
    string Id,
    PluginGeneration? Generation,
    string RuntimeType,
    DateTimeOffset ExpiresAt);
```

Handle 来源：

- PluginContext capability/service；
- active PluginPage/PageSession；
- ReactiveRegion；
- 普通响应对象/属性、Computed、Effect；
- job/resource；
- object factory；
- 上一次 reflection 返回值。

Generation swap 时：

- 旧 generation object handle 全部失效；
- reflection metadata cache 随 generation 释放；
- 不允许 stable static dictionary 长期持有 plugin `Type`；
- stale handle 返回 generation mismatch，而不是悄悄调用旧实例；
- timeline 记录谁创建和使用了 handle。

参数转换：

- JSON/structured MCP value 转目标参数；
- stable contract codec；
- enum、nullable、collection、record；
- object handle 作为实例或参数；
- 不自动从 root DI 猜测任意缺失参数；
- ref/out 在 result envelope 返回。

安全与便利策略：

```text
Development + stdio/loopback + explicit --reflection invoke
  → 可按本地 policy 直接调用任意方法

Remote HTTP
  → 默认不发布 invoke capability
  → 必须额外 dangerous development override

Production
  → 编译/启动时强制关闭 Dev Reflection Plane
```

本地开发 approval policy：

```text
ask            每次潜在变更调用确认
trusted-local  显式启动授权后直接执行，仍全量审计
deny           只允许 inspect
```

`trusted-local` 用于用户明确授权 AI 接管开发调试的场景。

任意反射调用的结果不自动成为框架支持的正式 API。它可能：

- 创建无 owner 资源；
- 修改静态状态；
- 绕过事务；
- 触发不可逆副作用；
- 阻止 ALC 卸载；
- 破坏当前 circuit。

因此每次调用都必须进入 Dev Reflection timeline/audit，并能在 reload leak 报告中显示反射创建或持有的对象句柄。

### 18.12 AI 友好的额外能力

建议纳入蓝图：

- `why` API：解释 Fiber Pending、Region Render、Effect rerun、CSS class change、cache stale、generation pin；
- snapshot diff：比较 reload 前后 plugin/reactive/CSS/circuit graph；
- deterministic reproduction bundle：配置、manifest、lock、redacted state、timeline、日志和测试命令；
- record/replay：重放 plugin lifecycle、action 和 invalidation 事件；
- source/generated-code links；
- schema/catalog resources；
- invariant registry：让插件声明并运行自检；
- health probe registry；
- diagnostic recipe registry；
- AI-safe dry run；
- suggested fix 只作为诊断，不自动修改；
- browser/server correlation；
- test fixture generation；
- unload root-path analysis：报告从 stable root 到旧 plugin object 的引用路径。

## 19. 可观测性与开发诊断

### 19.1 Effective Graph

开发工具应展示：

```text
Plugin entry
  package/version/generation
  state
  required capabilities
  resolved providers
  optional capabilities
  owned effects
  active leases
  pages/routes/actions/jobs
  CSS templates/bindings
  asset revisions
  last reload reason
  last failure
```

### 19.2 Reactive Graph

```text
CustomerPage/Results
  reads:
    search v12
    customer-resource v5
    page-size v3

  css bindings:
    opacity
    grid-template-columns

  owner:
    z.crm generation 27
```

### 19.3 Reload 日志

成功示例：

```text
[HMR] z.crm generation 28 staged in 318 ms
[HMR] affected closure: z.crm -> z.dashboard
[HMR] migrated 7/7 state slots
[HMR] rebuilt 3 derived nodes and 2 effects
[HMR] installed 2 CSS templates before swap
[HMR] switched 4 page sessions
[HMR] old leases drained in 41 ms
[HMR] old ALC collected
[HMR] total 612 ms
```

失败示例：

```text
[HMR] candidate rejected
plugin: z.crm
generation: 29
cause: missing capability IPluginDatabase
old generation 28 remains active
```

## 20. 测试与生产验收

### 20.1 P0 Hot Reload Lab

必须先验证：

#### A. C# UI / RenderTree

- `if`、`switch`、`foreach + key`；
- nested regions；
- EventCallback；
- forms/validation；
- Static SSR；
- Interactive Server；
- 无 dynamic `sequence++`；
- 与等价 Razor baseline 对比 render frames、diff 和 allocation。

#### B. 细粒度响应

- dynamic dependencies；
- Computed lazy recompute；
- Transaction batching；
- Effect teardown；
- Resource cancellation；
- region-local render；
- off-circuit update marshal；
- cyclic dependency diagnostic。

#### C. Runtime CSS

- CSS metadata catalog parity；
- representative property/value/unit/function coverage；
- selector/pseudo/at-rule/container/media/supports coverage；
- raw/unsafe escape diagnostic；
- 普通响应属性 direct binding；
- value change class/rule/cache 不增长；
- structural variant；
- theme switch；
- SSR/hydration；
- Fast/Strict CSP；
- metadata HMR；
- plugin generation HMR；
- 无 FOUC；
- owner cleanup。
- build-time/runtime CssProgram canonical parity；
- cascade layer and winning declaration diagnostics；
- typed component part overrides；
- base DOM/CSS only、component only、mixed tree 三种页面产生一致 renderer/HMR 行为。

#### D. Plugin dependency closure

图：

```text
A
↑
B
↑
C

D independent
E optional -> A
```

替换 A：

- reload A/B/C；
- D 不变；
- E 按 optional policy 处理；
- provider-first stage；
- consumer-first retirement。

#### E. 失败回滚

- compile failure；
- manifest failure；
- missing capability；
- config validation failure；
- CSS serialization failure；
- probation failure；
- state migration failure；
- asset preload failure。

所有 pre-swap 失败保持旧 generation 完整可用。

#### F. 多 circuit

- 至少 10 个同时打开插件页面的 circuit；
- reload 全部迁移；
- 慢 circuit 有超时；
- 旧 event delegate 最终释放；
- old UI lease 归零；
- old ALC 可回收。

#### G. 1000 次 reload

- old ALC WeakReference 全部死亡；
- Fiber/effect/lease 归零；
- CSS owner 归零；
- JS reference 归零；
- generation 目录可删除；
- heap 不持续增长。

#### H. AI/MCP/DevTools/Reflection

- MCP resources 和 DevTools inspector 返回同一 snapshot 数据；
- snapshot 带 generation/epoch/timestamp/redaction；
- pagination、byte budget 和 truncation 正确；
- read-only tool 不产生状态变化；
- mutating action 权限、risk、timeout、cancellation、audit 正确；
- plugin contribution 卸载后从 tool/resource/inspector/timeline catalog 消失；
- `dev_reflect_invoke` 可调用 public/private/static/instance/generic/async 方法；
- object handle 随 generation swap 失效；
- reflection metadata 不阻止旧 ALC 回收；
- production profile 不发布 Dev Reflection；
- browser diagnostic bridge 能关联 DOM marker、source、CSS owner 和 plugin generation；
- open-in-Rider 只使用本机开发 source map；
- snapshot diff 能解释 reload 前后 Fiber/响应属性/CSS/lease 差异。

### 20.2 P1 ZUI 基础集

只实现：

- ThemeProvider；
- Box；
- Stack；
- Text；
- Button；
- TextField；
- Form；
- Dialog；
- Toast；
- Table 基础版；
- focus/portal/keyboard/a11y 基础。

不迁移旧 ZUI 全部组件。

每个基础组件必须通过 dogfood gate：

- 公共类型和入口统一 `Z` 前缀；
- 原生 primitive 保持精确大写 HTML/SVG tag；
- 不发布无前缀组件别名；
- 实现只使用公开 DOM/CSS/Behavior API；
- 不出现私有 CSS shortcut；
- 用户可用低层 DSL 重建其核心视觉和行为；
- root/parts/instance override 可检查；
- 与原生元素混用不创建额外上下文；
- runtime CSS、theme、SSR、HMR、a11y 和 DevTools 全部通过。

### 20.3 P2 插件纵向切片

插件：

```text
Auth
  ↓
CRM
  ↓ optional
Approval
```

验证：

- manifest 生成；
- dependency graph；
- route/action；
- permission/navigation；
- Postgres；
- Redis Near Cache；
- migration plan；
- package/signature/hash；
- enable/disable；
- code/config reload；
- rollback。

### 20.4 P3 WebView Slice

同一 Login/CRM 页面：

- Web Host；
- WPF 或 MAUI BlazorWebView；
- 相同 ZUI 组件；
- `IClipboard` 或 `IFilePicker` 两种实现；
- CSS、字体、主题、导航和静态资源验收。

## 21. 实施阶段与停止门

### 阶段 R0：文档和 API 评审

交付：

- 本蓝图；
- Context/Fiber/Effect API 草案；
- 普通响应对象/Computed/Effect API 草案；
- Runtime CSS API 草案；
- HotState protocol；
- reload classification。

停止门：未审阅批准前不实现框架骨架。

### 阶段 R1：Hot Reload Lab

预计工作量级：5–10 个专注开发日，取决于 Blazor event delegate 和 ALC 可回收性。

停止门：如果插件 Page composer 在多 circuit 下仍不能稳定释放旧 ALC，则保留同一公共 API，但把生产 plugin swap 降级为 process generation；开发方法体继续使用 Metadata Hot Reload。

### 阶段 R2：Runtime CSS 与 Reactive Kernel

预计工作量级：1–2 周形成生产骨架，不含完整组件库。

交付必须包括 CSS metadata catalog、typed DOM、完整 property/value/unit 基线、selector/at-rule、dynamic slots、cascade layers 和 build-time/runtime `CssProgram` parity。

停止门：如果动态值更新导致 rule/class/cache 线性增长，或组件库需要绕过公开 CSS DSL 才能实现基础组件，停止组件扩展并修复 registry/DSL 模型。

### 阶段 R3：Plugin Kernel 与 CLI

预计工作量级：1–2 周形成单节点纵向切片；多节点协调另计。

停止门：没有 rollback、effect ownership 和 leak acceptance 之前，不开放第三方插件 SDK。

### 阶段 R4：全栈 CRM Slice

验证真实表单、权限、数据库、近缓存、action、reload 和 rollback。

实现基线（2026-08-28）：仓库已包含稳定 sample contracts 与
`Auth → CRM → optional Approval` 三个单包 LivePlugin。CRM 默认内存运行，可配置 Npgsql
10.0.3 与 Redis Near Cache；提供真实 ZUI 表单/表格、typed loader/action、幂等创建、
permission/navigation、generated JSON、checksummed migration contribution。纵向测试通过
generated manifest 启动三插件、SSR CRM 页面、匿名拒绝、幂等 action、缓存读取，并验证 CRM
变化只保留 Auth、级联重载 CRM/Approval 且无 retirement failure。PostgreSQL runner 使用
transaction advisory lock、checksum drift、additive/destructive gate 和原子 ledger；真实
PostgreSQL/Redis 分别由 `BLAZORHYPER_POSTGRES_TEST` / `BLAZORHYPER_REDIS_TEST` 环境门控制，
未提供时明确计为 skipped。

### 阶段 R5：AI/MCP/DevTools Slice

交付：

- Observation/Action/Inspector/Timeline/Command registries；
- local STDIO MCP；
- built-in DevTools inspector；
- Dev Reflection inspect/invoke；
- plugin/reactive/CSS/reload resources；
- reflection handle generation invalidation；
- redaction、audit 和 production-off gate。

停止门：如果 MCP、DevTools 和测试读取的不是同一个内部 snapshot API，停止扩展工具面并消除重复数据路径。

### 阶段 R6：组件库扩展

只在至少两个真实业务插件需要同一组件时抽取新公共 ZUI 组件。

## 22. 非目标

首版不做：

- 任意不可信进程内插件；
- 所有 .NET 类型都可热卸载；
- 任意第三方 Blazor Component 作为 LivePlugin 类型；
- 完整 Qwik 式 browser resumability；
- 自定义浏览器 JS framework；
- 全量旧 ZUI 组件迁移；
- JSON Schema 页面 DSL；
- Schema-driven Form 平台；
- 微服务强制拆分；
- 完整多租户 shell；
- 所有 UI 响应属性分布式同步；
- 生产自动执行破坏性数据库 migration；
- 在 .NET 11 GA 前承诺稳定 1.0 plugin ABI；
- 把原始任意反射调用作为生产远程管理 API；
- 让 AI 绕过 permission/risk/approval/audit；
- 让 MCP schema 成为内部 runtime 的唯一抽象；
- 让 DevTools、MCP 和测试各自通过不同反射路径拼装状态。
- 让 ZUI 组件拥有业务用户无法调用的私有 CSS/RenderTree 能力；
- 把低层 DOM/CSS DSL 降级为仅供组件库内部使用；
- 强制用户只能用高层组件，或禁止基础元素与组件混用；
- 为静态组件样式和用户运行时样式维护两套不兼容的 CSS 语义。
- 同时发布 `Card`/`ZCard`、`Button`/`ZButton` 等含糊别名；
- 允许业务插件占用保留 `Z` 前缀伪装成共享组件。

## 23. 已批准决策

2026-08-27 用户授权按完整蓝图持续实施，并授权实现期技术决策由维护者直接拍板。以下决策全部接受，作为实现与验收的约束：

1. 是否接受 LivePlugin 页面不能直接声明 `ComponentBase`，而必须使用 `PluginPage.Compose(Ui)`？
2. 是否接受 HostPlugin 结构变化以 host generation restart 为正式合同，而不是承诺进程内热卸载？
3. 是否接受 runtime CSS 默认把普通数值当作 dynamic slot，后续再由 generator 折叠编译期常量？
4. 接受普通响应属性的 direct CSS binding 作为一等 API，使用属性读取表达式建立绑定，不暴露 `Signal<T>.Value`。
5. 是否接受自动依赖追踪只覆盖同步执行，异步统一通过 `Resource`？
6. 是否接受 root DI 只放稳定服务，LivePlugin 业务服务进入 typed PluginContext？
7. 是否接受默认 `INVALIDATE + ReplayOrClear` 的 Near Cache 策略？
8. 是否接受第一阶段只做 Hot Reload Lab，不先建设完整组件库？
9. 采用 `apps/packages/plugins/tests` 目录；只有发布示例使用 `samples`，避免同一项目在两个目录重复出现。
10. 保留 `BlazorHyper` 产品名、CLI `z`、包前缀 `ZFramework` / `Zui`；在 0.x 阶段验证商标与包名可用性。
11. 是否接受 Observation/Action/Inspector/Timeline/Command 作为统一控制面，MCP 只做 adapter？
12. 是否接受 LivePlugin 可以贡献 Inspector、Timeline、Command 和 Agent Action，且随 Fiber 自动撤销？
13. 是否接受开发态 `--reflection invoke` 可调用任意公开/非公开静态/实例方法，并允许按 `trusted-local` 策略免逐次确认？
14. 是否接受任意反射对象句柄严格绑定 generation，reload 后旧 handle 必须失效？
15. 是否接受 production profile 对 Dev Reflection 采用 fail-fast，而不是仅隐藏 UI？
16. 是否接受完整 typed DOM/CSS DSL 作为与组件库同等正式、长期兼容的用户 API？
17. 接受 ZUI 组件库只能使用公开 DOM/CSS/普通响应对象/Behavior 原语自举，不提供内置组件私有特权。
18. 是否接受用户在同一 UI 树中任意混用基础元素、runtime CSS、Behavior、ZUI 组件和业务组合组件？
19. 是否接受固定 cascade layer、typed parts 和 instance/user override 作为组件样式覆盖合同？
20. 是否接受原生 tag 使用全大写、共享 ZUI 组件统一 `ZPascalCase`、业务组合使用领域 PascalCase 的强制命名合同？
21. 接受响应式系统主要采用 Svelte 式读取依赖与局部失效语义，但业务表面必须是普通 C# 对象和属性；禁止 React Hook/`setState` 心智模型，也禁止 Vue/ref 式 `.Value` 容器。

## 24. 参考资料

- [Svelte `$state`](https://svelte.dev/docs/svelte/$state)
- [Svelte `$derived`](https://svelte.dev/docs/svelte/$derived)
- [Svelte `$effect`](https://svelte.dev/docs/svelte/$effect)
- [SvelteKit documentation](https://svelte.dev/docs/kit)
- [Qwik resumability](https://qwik.dev/docs/concepts/resumable/)
- [Qwik serialization boundaries](https://qwik.dev/docs/guides/serialization/)
- [Qwik route loaders](https://next.qwik.dev/docs/route-loader/)
- [DeepSeek Harness architecture](https://github.com/deepseek-ai/deepseek-harness/blob/master/docs/architecture.md)
- [DeepSeek Harness Cordis primer](https://github.com/deepseek-ai/deepseek-harness/blob/master/docs/cordis-primer.md)
- [DeepSeek Harness lifecycle and effects](https://github.com/deepseek-ai/deepseek-harness/blob/master/docs/cordis-tutorial/02-lifecycle-and-effects.md)
- [DeepSeek Harness composition and HMR](https://github.com/deepseek-ai/deepseek-harness/blob/master/docs/cordis-tutorial/06-composition-and-hmr.md)
- [Redisson local cached collections](https://redisson.pro/docs/data-and-services/collections/)
- [.NET Hot Reload](https://learn.microsoft.com/dotnet/core/tools/dotnet-watch)
- [MetadataUpdateHandler](https://learn.microsoft.com/visualstudio/debugger/hot-reload-metadataupdatehandler)
- [AssemblyLoadContext unloadability](https://learn.microsoft.com/dotnet/standard/assembly/unloadability)
- [Blazor RenderTree advanced scenarios](https://learn.microsoft.com/aspnet/core/blazor/advanced-scenarios)
- [Blazor Hybrid](https://learn.microsoft.com/aspnet/core/blazor/hybrid/)
- [Razor Class Libraries](https://learn.microsoft.com/aspnet/core/blazor/components/class-libraries)
- [CSS Working Group drafts](https://drafts.csswg.org/)
- [MDN CSS reference](https://developer.mozilla.org/en-US/docs/Web/CSS/Reference)
- [Vue application plugins](https://vuejs.org/guide/reusability/plugins)
- [Vue provide/inject](https://vuejs.org/guide/components/provide-inject)
- [Vue DevTools features](https://devtools.vuejs.org/getting-started/features)
- [Vue DevTools Plugin API](https://devtools.vuejs.org/plugins/api)
- [Model Context Protocol server features](https://modelcontextprotocol.io/specification/2025-06-18/server/index)
- [Model Context Protocol authorization](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization)
- [MCP 2026-07-28 specification changes](https://blog.modelcontextprotocol.io/posts/2026-07-28/)
- [MCP C# SDK concepts](https://csharp.sdk.modelcontextprotocol.io/concepts/index.html)

## 25. 审阅后的预期输出

本蓝图审阅完成后，应产生四份更窄的公共合同文档：

1. `plugin-context-fiber-effect-contract.md`；
2. `reactive-page-ui-contract.md`；
3. `runtime-css-contract.md`；
4. `ai-observation-action-mcp-contract.md`。

四份合同确认后，才进入 R1 Hot Reload Lab。第一批代码只验证纵向切片和停止门，不承诺兼容旧 ZUI，也不承诺稳定插件 ABI。
