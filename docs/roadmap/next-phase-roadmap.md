# BlazorHyper 下一阶段实施路线

> 状态：N1-N6 已实现并通过完整门禁；N7 尚未开始
> 日期：2026-08-28  
> 起始基线提交：f311bbe
> 范围：Web-first 真实宿主、热重载 Harness、MCP/AI 调试、生产插件运维、真实 Provider 验收  
> 本文不授权在规划审阅完成前扩展 WebView 或大规模组件库

实施收口（2026-08-28）：N1-N6 的 Host、热重载、MCP、插件 Store、live provider、性能、
安全与发布门已经完成。最终证据和可重复命令见
`docs/acceptance/production-readiness-2026-08-28.md`。本路线正文保留实施前差距分析，作为
决策背景；不应再把其中的“当前缺口”理解为当前仓库状态。

## 1. 实施前判断（历史）

BlazorHyper 当前已经具备较完整的库级基础：

- 普通 C# 属性形式的细粒度响应式运行时；
- typed DOM、完整生成式 CSS 目录、运行时 CSS 与动态槽位；
- Behavior 生命周期与浏览器 Top Layer；
- Z 前缀基础组件；
- 插件依赖图、Fiber、Effect、lease、generation swap、rollback 和 ALC 回收；
- package/hash/signature、API/页面/静态资源 contribution；
- Observation/Action/Inspector/Timeline/Command 控制面；
- MCP adapter 与开发期任意反射调用；
- Redis Near Cache、PostgreSQL migration 和 Auth/CRM/Approval 测试切片。

但当前可执行 Web Host 仍主要是 ZUI 演示宿主，库内能力没有形成一个完整产品闭环：

- Host 注册了 PluginGenerationManager，但没有加载真实插件 profile；
- Auth/CRM/Approval 只在测试中被手工激活；
- Router 没有把未匹配路径交给 PluginOutlet；
- PluginDevelopmentCoordinator 与 PluginSourceWatcher 没有接入 Host；
- z dev 仍主要是 dotnet watch 包装；
- z mcp serve 创建独立的空 PluginGenerationManager，看不到正在运行的 Web Host；
- CssRegistry、ReactiveRuntime、Behavior Registry 已有 Snapshot，但未注册为内建 Observation；
- live Redis/PostgreSQL 验收仍由环境变量控制并默认 Skip。

因此，现有 0.1 验收应理解为“内核和独立能力的生产基线”，还不是“端到端应用脚手架已经完整生产可用”。

## 2. 下一阶段总目标

下一阶段使用一个可在浏览器中直接验收的目标约束所有工作：

> 启动 BlazorHyper.Web 后自动加载 Auth、CRM 和 Approval；浏览器能够访问真实 CRM 页面；
> 修改 CRM 插件 C# 后自动构建并原子热替换，页面状态按合同保留；MCP 能读取同一个运行中
> Host 的插件、路由、响应图、CSS、Behavior、circuit、缓存和 reload 状态，并可在
> Development 模式下使用任意方法调用辅助诊断。

在这条链完成前：

- 不扩展大而全的 ZUI 组件库；
- 不增加第二套 renderer；
- 不推进 WPF/MAUI WebView；
- 不继续拆分 csproj；
- 不让 MCP、DevTools 和测试分别维护不同状态模型。

## 3. 设计原则

### 3.1 先接通能力，再扩充能力

下一阶段优先处理“已有能力未接入 Host”的问题，不继续堆放孤立的底层类型。

### 3.2 开发与生产共用同一个插件运行时

两种环境只在插件来源和信任策略上不同：

| 环境 | 插件来源 | 信任与重载 |
|---|---|---|
| Development | 插件项目目录和开发描述符 | 自动构建、generation swap、允许未签名开发产物 |
| Production | 已验证、签名、不可变的 zplugin 包 | trust store、lock、atomic profile、last-known-good |

二者最终都转换为相同的 PluginProfileEntry、PluginCandidateSource 和
PluginGenerationManager.ApplyAsync 流程。

### 3.3 用户业务代码保持纯 C#

纯 C# 是应用和插件作者合同，不要求框架宿主内部不存在任何 Razor 或 JavaScript。
用户页面、插件页面、状态、CSS、Behavior 和组件组合不应要求作者维护 Razor 文件。

### 3.4 热重载选择最小正确边界

| 变化 | 处理 |
|---|---|
| 普通响应属性值 | 本地细粒度更新 |
| CSS 动态槽位 | 浏览器 CSS variable batch |
| Host 方法体与普通 Compose | Metadata Update |
| LivePlugin 代码或结构 | immutable build stage + generation swap |
| 插件配置、provider、依赖 | 受影响 Fiber closure reload |
| Root DI、middleware、TFM、项目图 | Host restart + 浏览器 reload/checkpoint |
| migration | 显式 gate，不自动热换 |

### 3.5 验收必须覆盖真实进程边界

单元测试证明算法和合同；真实 Host、Chrome、两个进程、Redis 和 PostgreSQL 才能证明
端到端生命周期、故障恢复与多节点一致性。

## 4. Razor 收敛方案

### 4.1 当前 Razor 使用情况

当前 BlazorHyper.Web 有 6 个 Razor 文件：

| 文件 | 当前职责 | 建议 |
|---|---|---|
| Components/App.razor | HTML document、HeadOutlet、Routes、Blazor SDK script | 保留为框架内部宿主壳 |
| Components/Routes.razor | Router、RouteView、FocusOnNavigate | 保留或收敛为极薄框架壳 |
| Components/_Imports.razor | Razor 编译作用域 import | 保留；它不是业务 UI |
| Components/Pages/Home.razor | HomeView 的 routable adapter | 已由生成式 C# route adapter 替代 |
| Components/Pages/Error.razor | Host 错误页 adapter | 已由纯 C# ErrorPage 替代 |
| Components/Pages/NotFound.razor | Host 404 adapter | 已由纯 C# NotFoundPage 替代 |

### 4.2 不追求物理上的零 Razor

不建议把 App.razor 强行改写为手工 RenderTreeBuilder：

- document、html、head、body、DOCTYPE、HeadOutlet 和 SDK script 使用 Razor 最直接；
- 手写序号和 RenderTreeBuilder 会降低可读性并增加 Blazor SDK 升级风险；
- 它是脚手架内部生成的稳定基础设施，不是业务作者需要维护的页面；
- 对热重载、运行时性能或发布体积没有可测量收益。

同理，Routes.razor 只有稳定 Router 基础设施。可以进一步包成框架组件，但不应为了减少
文件数量而制造复杂的 C# RenderTree 代码。

### 4.3 目标合同：业务作者零 Razor

最终新建应用和插件时，业务作者只需要 C#：

~~~csharp
[ZRoute("/")]
public sealed class HomePage : ZPage<HomeState>
{
    public override HomeState CreateState(PageContext context) => new();

    public override void Compose(Ui ui, HomeState state)
    {
        ui.ZCard(card =>
            card.Body(body => body.ZText($"Count: {state.Count}")));
    }
}
~~~

ZPage<TState> 是普通框架页面定义，不继承 ComponentBase。Zui.Generators 生成内部 adapter：

~~~text
HomePage                     用户普通 C# 页面
        ↓ source generator
HomePageRouteAdapter         public hidden ComponentBase + RouteAttribute
        ↓
ZuiView                      稳定 renderer
        ↓
HomePage.Compose(Ui, state)
~~~

Blazor 通过 exported types 发现路由组件，因此生成 adapter 在 CLR 层必须是 public；它使用
EditorBrowsable(Never) 从 IntelliSense 隐藏，且不属于手写或承诺兼容的公共 API。生成
adapter 只做：

- RouteAttribute；
- 页面 state 创建和销毁；
- ZuiView Compose/State 参数；
- route/query 参数映射；
- loader/resource 生命周期；
- source location；
- Metadata Update 通知；
- Host 页面级错误边界。

业务页面本身仍是普通 C# 对象。

### 4.4 插件路由不生成 Razor

LivePlugin 已经使用 PluginPage.Compose(Ui)。插件页面继续通过 stable catch-all route 和
PluginOutlet 渲染，不为每个插件生成 Razor 文件，也不让插件程序集声明 ComponentBase。

推荐 Host 路由：

~~~text
/                     Host 首页
/error                内建错误页
/dev                  Development-only 控制面
/{**pluginPath}        PluginOutlet 稳定入口
~~~

### 4.5 Error 与 NotFound

Error 和 NotFound 不应成为每个应用重复维护的 Razor 模板。建议下沉到 ZFramework.Web：

- ZHostErrorPage；
- ZHostNotFoundPage；
- 允许应用通过纯 C# Compose delegate 替换外观；
- 保留 request/correlation ID；
- Production 不泄露异常；
- Development 可链接 MCP timeline 和 reflection inspect。

### 4.6 路由变化的热重载边界

- 修改 Compose 方法体：Metadata Update；
- 修改普通响应属性：细粒度更新；
- 修改页面标题或静态文本：Metadata Update；
- 新增/删除 ZRoute 或修改 route pattern：生成程序集结构变化，正式分类为 Host restart；
- LivePlugin route contribution 变化：plugin generation swap，不重启 Host。

### 4.7 Razor 收敛验收

新脚手架生成后应满足：

- 应用作者创建页面不写 Razor；
- 插件作者创建页面不写 Razor；
- Host 内只保留 App.razor、Routes.razor 和 _Imports.razor 三个基础设施文件；
- Home、Error、NotFound 不再需要手写 Razor adapter；
- source generator 生成的 route adapter 可被 Rider 正确分析；
- Compose 方法体热更新不重启 Host；
- route 元数据变化明确触发 Host restart；
- 生成代码不成为公共 ABI。

此方案比物理零 Razor 更稳定，也符合“纯 C# 是用户合同”的既定边界。

## 5. 阶段 N1：真实 Web Host 闭环

### 5.1 统一宿主配置

在现有 ZFramework.Web 中增加：

~~~text
BlazorHyperHostOptions
PluginProfileLoader
PluginHostService
PluginHostHealth
LastKnownGoodProfileStore
~~~

职责：

- 启动时读取 profile；
- 验证依赖、版本、hash 和签名；
- 激活 PluginGenerationManager；
- 启动失败时恢复 last-known-good；
- 关闭时等待 UI/API/job/stream lease drain；
- 暴露 readiness 和 health。

不为这些类型新建 csproj。

### 5.2 真实路由与导航

- Catch-all route 把插件路径交给 PluginOutlet；
- 从 PluginShellContributions.Navigation 生成导航；
- 只显示当前 ClaimsPrincipal 有权限访问的入口；
- generation swap 后自动更新；
- contribution 撤销后不残留 UI。

### 5.3 身份桥接

统一身份链：

~~~text
Auth Plugin IIdentityContext
        ↓
Host AuthenticationStateProvider
        ↓
PluginOutlet / API Gateway / MCP caller
~~~

页面权限、API 权限、MCP scope 和 Action 权限必须使用同一个 ClaimsPrincipal。

### 5.4 N1 验收门

1. 启动 Host 自动激活 Auth、CRM、Approval；
2. /crm/customers 由真实 PluginOutlet 渲染；
3. 匿名用户收到 forbidden；
4. 开发身份可以查看和创建客户；
5. API Gateway 处理真实 CRM action；
6. 插件静态资源可读取；
7. 导航随插件启停出现或消失；
8. Host 退出后 Effect、lease 和 ALC 正常释放；
9. Production 不可信包不能启动；
10. 启动失败恢复 last-known-good。

预计工作量级：3 至 5 个专注开发日。

## 6. 阶段 N2：完整热重载 Harness

### 6.1 z dev 成为开发编排器

目标结构：

~~~text
z dev
├─ 启动 Web Host
├─ 建立 Development plugin profile
├─ 注册 PluginDevelopmentCoordinator
├─ 启动 PluginSourceWatcher
├─ 接入 build/reload timeline
├─ 启动同 Host MCP
├─ 汇总编译诊断
├─ 选择 Metadata/Plugin/Host reload 边界
└─ 维护浏览器 checkpoint
~~~

### 6.2 插件热替换流程

1. debounce 文件变化；
2. 在不可变 staging 目录构建；
3. 验证 generated manifest 和 source fingerprint；
4. 验证依赖 closure；
5. 创建新 collectible ALC；
6. Configure/Restore/Start；
7. 等待所有 snapshot subscriber 和浏览器 render acknowledgement；
8. 原子交换；
9. 旧 generation drain；
10. ALC WeakReference audit。

任何阶段失败都保留 last-known-good。

### 6.3 Host restart checkpoint

保存最小开发状态：

~~~text
route
query
scroll position
focused element
explicit HotState
development identity
recoverable form draft
~~~

Host 进程重启后浏览器执行完整 reload，再从 checkpoint 恢复。不要尝试复用旧 Blazor
Server circuit。

### 6.4 N2 验收门

- Host Compose 方法体修改后页面不刷新且状态保留；
- 插件结构变化使用 generation swap；
- 编译失败时旧页面继续可用；
- Configure/Start 失败自动 rollback；
- 10 个并发 circuit 全部确认新 generation；
- 连续 100 次 swap 无旧 ALC 残留；
- Host restart 后 route、身份和显式 HotState 恢复；
- 不相关插件不重载；
- Metadata Update 可见目标小于 200 至 500ms；
- 单插件 generation swap 目标小于 2 秒。

预计工作量级：5 至 8 个专注开发日。

## 7. 阶段 N3：MCP 与 AI 调试闭环

### 7.1 单一运行时拓扑

MCP 必须连接正在运行的 Host：

~~~text
BlazorHyper.Web
├─ PluginGenerationManager
├─ Reactive/CSS/Behavior/Circuit registries
├─ Unified Control Plane
└─ HTTP MCP /mcp
          ↑
IDE/Codex 直接连接
          ↑
可选 STDIO 薄代理
~~~

STDIO adapter 不再创建独立 PluginGenerationManager。它只能代理到明确选择的当前 Host，
或与 Host 运行在同一个进程。

### 7.2 第一批内建 Observation

~~~text
system.summary
plugins.graph
plugins.fibers
plugins.effects
plugins.leases
plugins.unload
routes.catalog
routes.match
permissions.catalog
navigation.catalog
reactive.graph
reactive.pending
reactive.errors
css.templates
css.owners
css.unsafe
behaviors.registry
circuits.sessions
reload.timeline
cache.status
migrations.status
~~~

直接适配现有 Snapshot API，不通过另一套反射模型重新拼装。

### 7.3 Development-only Command/Action

~~~text
plugin.reload
plugin.rollback
plugin.disable
reactive.flush
cache.clear
snapshot.capture
host.request-restart
reflection.inspect
reflection.invoke
~~~

所有 mutating/dangerous 调用必须经过 scope、risk、approval、timeout、audit、correlation ID
和 generation handle 校验。

### 7.4 浏览器调试边界

框架不重写 Chrome DevTools Protocol。框架暴露稳定 DOM marker：

~~~text
data-zui-node
data-z-component
data-plugin-owner
data-generation
source file/line
CSS template hash
~~~

AI 再通过 Chrome 读取 DOM、computed style、console、network 和 performance。

### 7.5 N3 验收门

对 Pending 插件、CSS variant 超限、旧 generation lease、Redis sequence gap 或响应式错误，
AI 必须能够：

1. 读取同一个 Host 的一致快照；
2. 找到 owner、generation 和 source；
3. 解释根因；
4. 只在授权后调用 Action；
5. 在 Timeline 中看到完整审计链。

预计工作量级：4 至 7 个专注开发日。

## 8. 阶段 N4：生产插件运维闭环

实现基线（2026-08-28）：PluginStore 与 z plugin 已覆盖 trust、install、upgrade、
enable/disable、rollback、list、inspect、doctor；Production Host 重新验证 active profile，
失败时恢复未改写的 last-known-good。Archive/stage/profile 使用不可变内容地址和原子 pointer，
doctor 检查所有历史 profile、stage、签名、expanded hash 与 archive SHA-256 companion。

### 8.1 CLI

~~~text
z plugin install
z plugin enable
z plugin disable
z plugin upgrade
z plugin rollback
z plugin list
z plugin inspect
z plugin doctor
~~~

### 8.2 插件存储

~~~text
plugin-store/
├─ packages/             immutable archives
├─ stages/               verified expanded generations
├─ profiles/             desired composition
├─ lock/                 exact package/hash/signer lock
├─ active                atomic active profile pointer
└─ last-known-good
~~~

### 8.3 安全策略

- trusted signer key ring 和 rotation；
- package size/file count/expanded bytes budget；
- zip traversal、symlink 和 decompression bomb 防护；
- manifest 与 package/hash/source fingerprint 绑定；
- Production 禁止未签名插件；
- 启动时重新验证 active profile；
- crash recovery；
- 明确 ALC 不是不可信代码沙箱。

### 8.4 N4 验收门

- upgrade 失败保留旧 generation；
- stage/swap 中途终止后重启恢复一致状态；
- profile 与 lock 不一致时拒绝启动；
- disable 后 UI/API/job/asset 全部撤销；
- lease 未 drain 前不删除旧 stage；
- 多节点共享唯一 active generation pointer。

预计工作量级：4 至 7 个专注开发日。

## 9. 阶段 N5：WSL Docker 与真实 Provider 验收

实现基线（2026-08-28）：独立 Debian Docker Compose 与 Windows loopback socat relay 已自动
编排。Redis 3/3、PostgreSQL 2/2 live tests 无 Skip；覆盖 stream gap clear、真实连接 kill
恢复、双 coordinator fencing CAS，以及并发 advisory-lock migration apply-once。每次运行按
Compose project 精确清理，现有 zadmin 资源保持不变。

### 9.1 当前环境核对

2026-08-28 只读检查结果：

| 项目 | 结果 |
|---|---|
| 默认 WSL | Debian，Running，WSL 2 |
| Kernel | Linux 6.18.33.2-microsoft-standard-WSL2 |
| 当前用户 | root |
| Docker CLI/daemon | 26.1.5+dfsg1 / 26.1.5+dfsg1 |
| Docker context | default |
| Storage | overlay2 |
| Cgroup | v2 |
| CPU / memory | 32 CPU / 约 62.7 GiB |
| Docker root | /var/lib/docker |
| Docker 磁盘 | 1007GB，总可用约 842GB |
| Docker Compose | 2.26.1-4 |
| 已缓存镜像 | postgres:18、postgres:18-alpine、postgres:18.4-alpine、redis:8.8.0-trixie |

环境可用于后续真实 Redis/PostgreSQL、多节点和故障注入验收。

### 9.2 现有容器隔离

当前 WSL Docker 中已有其他项目容器：

~~~text
pg-1
pg-2
redis-1
redis-2
redis-3
silo
~~~

它们属于现有 zadmin 环境。BlazorHyper 后续不得：

- 停止、重启或删除这些容器；
- 复用其数据库、Redis 数据、网络或卷；
- 使用 pg-1/pg-2 已占用的 5432/5433；
- 把测试 cleanup 指向共享 Docker 资源。

### 9.3 BlazorHyper 独立 Compose 方案

规划新增但本轮不创建：

~~~text
eng/environment/
├─ compose.integration.yml
├─ start-integration.ps1
├─ stop-integration.ps1
└─ environment-status.ps1
~~~

使用独立 Compose project：

~~~text
blazorhyper-dev
blazorhyper-test-<run-id>
~~~

要求：

- 不设置与其他项目冲突的 container_name；
- 独立 network；
- 独立 disposable volume；
- 仅绑定 127.0.0.1；
- PostgreSQL 使用单独高端口或动态端口；
- Redis 使用单独高端口或动态端口；
- healthcheck；
- 启动脚本输出 Windows 可用 connection string；
- 测试通过 try/finally 或脚本 teardown；
- 只有当前 run-id 创建的 volume/network/container 才能清理；
- 失败时先保留诊断日志，再执行定向 cleanup。

Development 可使用持久开发卷；Integration/CI 使用 disposable volume 并在成功后 down -v。

### 9.4 PostgreSQL 验收

- advisory lock；
- migration apply-once；
- checksum drift；
- 两节点并发 migration；
- 连接中断恢复；
- destructive migration gate；
- NpgsqlDataSource 生命周期与 pool 复用；
- plugin disable 不误删业务数据。

### 9.5 Redis 验收

- Pub/Sub invalidation；
- Stream replay；
- sequence gap；
- reconnect 后 ReplayOrClear；
- Near Cache stale read 窗口；
- generation compare-and-set；
- fencing token；
- Redis restart 与短时网络中断；
- 双 Host 进程一致性。

### 9.6 N5 验收门

- live provider 测试不再 Skip；
- 两个真实 Host 进程协调同一插件升级；
- 断线节点不能覆盖新 generation；
- stream 缺口后安全 clear/replay；
- migration 并发只执行一次；
- 测试资源按 run-id 精确清理；
- zadmin 容器和数据在前后对比中完全不变。

预计工作量级：3 至 5 个专注开发日。

## 10. 阶段 N6：性能、安全与发布门

### 10.1 性能

- 10/100/1000 ReactiveRegion；
- 10 万次普通属性写入；
- 10 万次动态 CSS 更新；
- 100 个并发 circuit；
- 100 次插件 reload；
- 大型 route/capability graph；
- Near Cache 命中与失效延迟；
- MCP 大快照分页与序列化；
- memory、GC、thread、handle 和 ALC 变化。

### 10.2 安全

- strict CSP nonce 接入真实 Host；
- 安全响应头；
- MCP loopback/origin/auth；
- Dev Reflection Production fail-fast；
- request/action/MCP response budget；
- Observation 与日志 redaction；
- NuGet vulnerability、Gitleaks、Trivy；
- package bomb/path traversal；
- Production 不暴露 /mcp、开发 UI 或任意反射。

### 10.3 发布

.NET 11 GA 后重新执行 restore、Release build、相关与全量测试、pack、publish、trimming、
Chrome、load、ALC leak、Redis/PostgreSQL 和安全扫描，再冻结 1.0 ABI。

预计工作量级：3 至 5 个专注开发日。

## 11. 阶段 N7：WebView

只有 N1 至 N6 的 Web 闭环通过后才开始。

第一片只选择 WPF 或 MAUI 之一：

- 同一个 CRM 页面；
- 同一个 Zui/Zui.Components；
- 同一个 PluginPage；
- 不复制 DOM/CSS/响应式系统；
- 新增一个 IClipboard 或 IFilePicker 平台实现；
- 验证静态资源、主题、导航、Dialog 和热重载。

不同时启动 WPF、MAUI 和 WinForms 三条线。

## 12. 实施提交边界

真正进入实现后按以下顺序提交，每个提交保持可构建：

1. docs(roadmap): reclassify the kernel baseline
2. feat(routing): generate pure-C# route adapters
3. refactor(web): move error and not-found pages into the host framework
4. feat(hosting): load and restore plugin profiles
5. feat(web): route plugin pages and navigation contributions
6. feat(auth): bridge plugin identity into web authorization
7. feat(dev): wire plugin watcher and generation reload
8. feat(dev): coordinate host restart and browser checkpoint
9. feat(agent): expose runtime snapshots through host MCP
10. feat(cli): make z dev orchestrate the complete harness
11. test(e2e): accept plugin HMR in Chrome
12. feat(ops): install, enable, disable and rollback packages
13. test(providers): accept live Redis and PostgreSQL in isolated WSL Docker

每次实现只运行相关测试；阶段结束运行阶段聚合门；里程碑结束才运行完整 Release gate。

## 13. 已落实的冻结决策

1. 开发插件使用项目目录自动构建，生产使用签名不可变包，二者进入同一 PluginProfile。
2. HTTP MCP 直接运行在 Web Host；STDIO 是当前 Host 的薄代理，不创建独立空运行时。
3. N1-N6 已完成；下一里程碑只能从 N7 的单一 WebView 切片开始。
4. 业务作者零 Razor；框架内部保留 App.razor、Routes.razor 和 _Imports.razor。
5. Home route adapter 由 Zui.Generators 生成，Error/NotFound 下沉为 ZFramework.Web 内建页面。
6. route 元数据变化属于 Host restart；LivePlugin route contribution 属于 generation swap。
7. WSL Debian 内独立 Docker 是后续真实 provider 验收环境。
8. BlazorHyper 使用独立 Compose project/network/volume/ports，不接触现有 zadmin 容器。
9. ZUI 组件只在至少两个真实业务页面重复需要时增加。
10. WebView 在 Web Host、HMR、MCP、Provider 和发布门完成后启动。

## 14. N7 开始前的讨论重点

N1-N6 不再等待设计讨论。开始 N7 前只讨论三个具体问题：

1. 第一片选择 WPF WebView2 还是 MAUI BlazorWebView；
2. 平台能力第一项选择 `IClipboard` 还是 `IFilePicker`；
3. Web Host 与 WebView 的发布、更新、签名和诊断边界如何分别落地。

在作出这三个选择前，不同时启动 WPF、MAUI、WinForms，也不复制第二套组件库或 renderer。
