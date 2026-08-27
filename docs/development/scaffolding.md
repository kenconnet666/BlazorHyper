# `z` 脚手架

```powershell
z doctor
z new app Acme --output .\Acme
z plugin new Orders --output .\plugins\orders
z view new CustomerCard
z component new Card          # 输出 ZCard，不会生成 ZZCard
z dev --project .\apps\web\Acme.Web.csproj --reflection invoke
z mcp serve --transport stdio --connect http://127.0.0.1:5076/mcp
```

STDIO 命令逐条代理 JSON-RPC 到正在运行的 Host Streamable HTTP MCP，只接受 loopback
HTTP(S) endpoint。它不加载插件、不创建独立 manager，也不会让 IDE 看到与浏览器不同的状态。

应用模板使用 Interactive Server，状态是 `[ReactiveState]` 普通 C# 对象，页面是实现
`IZRoutePage<TState>` 的普通 C# 类；`Zui.Generators` 生成 IntelliSense-hidden 的 routable
Blazor adapter 和稳定 `ZuiView`。插件模板通过 contribution
store 注册 `PluginPage`，不声明 collectible `ComponentBase`。仓库内开发传
`--framework-root C:\path\to\BlazorHyper` 可生成绝对 ProjectReference 并直接构建；正式
发行模板使用同版本 NuGet 包。
