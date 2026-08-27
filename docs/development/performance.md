# 性能基线

`eng/performance/run-baseline.ps1` 是 N6 的可重复性能与规模验收入口。它使用 Release
构建，运行真实框架类型和生命周期，不以 Mock 数字代替核心路径：

- 10、100、1000 个 `ReactiveRegion` 的一次细粒度失效与重渲染；
- 一个普通 C# 属性在单个事务中的 100,000 次写入；
- 两个动态 CSS slot 的 100,000 次求值，并校验 template/rule 不增长；
- 100 个 circuit lease 对 100 次插件 generation swap 的并行确认；
- 1000 节点 required capability 图，以及 1000 条插件路由的激活、建表和全量匹配；
- 100,000 次 Near Cache 命中和 1000 次跨 map 失效；
- 10,000 条 MCP Timeline 以每页 200 条完成 cursor 分页和 UTF-8 JSON 序列化。

每个场景都会校验功能不变量；任一数据丢失、旧 generation lease 未释放、CSS cache
增长、路由缺失或分页缺口都会让进程非零退出。耗时不采用易受机器负载影响的硬阈值，
而是写入带运行时、OS、架构和 CPU 数量的 JSON，供相同机器和 SDK 的提交间回归比较。
报告同时包含总分配量、托管内存、各代 GC、线程、句柄与 `AssemblyLoadContext` 数量变化。

运行：

```powershell
.\eng\performance\run-baseline.ps1
```

指定报告路径：

```powershell
.\eng\performance\run-baseline.ps1 -OutputPath C:\temp\blazorhyper-performance.json
```

完整本地门禁可追加 `-Performance`：

```powershell
.\eng\verify.ps1 -Performance
```

默认报告位于 `artifacts/performance/baseline.json`，属于一次性验收产物，不提交 Git。
基线中的 Near Cache 数字只度量框架内存层；Redis 网络、重连与 stream gap 使用
`eng/verify.ps1 -Providers` 的隔离 WSL Docker 门禁。收集稳定对比数据时应关闭调试器和
其他高负载程序，并连续运行至少三次取中位数。
