# `z` 脚手架

```powershell
z doctor
z new app Acme --output .\Acme
z plugin new Orders --output .\plugins\orders
z view new CustomerCard
z component new Card          # 输出 ZCard，不会生成 ZZCard
z dev --project .\apps\web\Acme.Web.csproj --reflection invoke
z mcp serve --transport stdio --reflection inspect
```

应用模板使用 Interactive Server，状态是 `[ReactiveState]` 普通 C# 对象，页面主体在
`HomeView.Compose(Ui)`；Razor 只承载 route 和稳定 `ZuiView`。插件模板通过 contribution
store 注册 `PluginPage`，不声明 collectible `ComponentBase`。仓库内开发传
`--framework-root C:\path\to\BlazorHyper` 可生成绝对 ProjectReference 并直接构建；正式
发行模板使用同版本 NuGet 包。
