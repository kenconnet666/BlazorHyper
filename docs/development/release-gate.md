# 发布门禁

`eng/release/verify-artifacts.ps1` 验证可发布产物，而不把临时包或 publish 目录提交到 Git。
默认流程是：

1. Release restore/build（由脚本自行执行，或通过 `-NoBuild` 复用外层门禁结果）；
2. 精确打包 14 个框架、ZUI、provider、工具和开发工具 NuGet 项目；
3. 生成 framework-dependent Web publish；
4. 为 `win-x64` 恢复 runtime pack，并生成 `partial` trimming 的 self-contained publish；
5. 启动裁剪后的真实可执行文件，验证 `/`、生产 CSP 和 Production 不暴露 `/mcp`；
6. 停止本轮进程，并在成功后只清理本轮 GUID 目录。

运行：

```powershell
.\eng\release\verify-artifacts.ps1
```

保留本轮产物供人工检查：

```powershell
.\eng\release\verify-artifacts.ps1 -KeepArtifacts
```

完整门禁中使用：

```powershell
.\eng\verify.ps1 -ReleaseArtifacts
```

裁剪发布先进行普通 runtime-specific restore，再用 `BuildProjectReferences=false` 裁剪已完成
Release 构建的应用闭包。这避免把 `PublishTrimmed` 全局传给 `netstandard2.0` analyzer/source
generator 项目；裁剪器仍处理最终 Web 应用及其运行时依赖。当前 SDK 是 .NET 11 preview，
SDK GA 后必须用相同入口重新生成基线，才能冻结 1.0 ABI 和最终发布体积。
