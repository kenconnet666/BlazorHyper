# WSL Docker Live Provider 验收

> 状态：N5 实现基线
> 日期：2026-08-28

## 环境

BlazorHyper 使用 Debian WSL 2 内的独立 Docker 26.1.5 与 Compose 2.26.1。测试环境不使用
Docker Desktop，也不复用现有 zadmin PostgreSQL、Redis、Silo 容器、网络或 volume。

~~~powershell
.\eng\environment\environment-status.ps1 -ProjectName blazorhyper-it-check
.\eng\environment\run-provider-tests.ps1
~~~

## 隔离

每次运行使用唯一 Compose project，例如 blazorhyper-it-12345：

- postgres:18.4-alpine；
- redis:8.8.0-trixie；
- 独立 network；
- tmpfs 数据；
- healthcheck；
- 固定测试账号；
- 成功或失败后 down --volumes --remove-orphans。

PostgreSQL 18 的数据根挂载在 /var/lib/postgresql，而不是旧版
/var/lib/postgresql/data。

## Windows 到独立 WSL daemon

独立 daemon 的 WSL loopback 端口不能可靠地由 Windows localhost 直接访问，WSL VM 多网卡
也受 Windows 网络边界隔离。测试不修改 netsh、系统防火墙或 portproxy。

WslTcpProxy.cs 在 Windows 127.0.0.1 上建立临时 listener。每个测试连接启动一个
wsl.exe + socat STDIO relay 到 WSL loopback。Compose 使用 local+1000 的 WSL 端口，避免
与 WSL 自动 forwarding 层争抢同一个 Windows socket。relay 只在测试脚本生命周期内存在。

## 覆盖

Redis：

- Pub/Sub update/invalidation；
- Stream replay；
- stream trim 产生 sequence gap 后安全 clear；
- Near Cache reconnect；
- 两个 coordinator 同 expected epoch 并发 stage，只有一个 CAS commit；
- fencing loser 写 Abort evidence；
- CLIENT KILL 真实断开连接后 multiplexer 恢复；
- generation event log。

PostgreSQL：

- deterministic checksum；
- destructive migration authority gate；
- 两个 runner 并发申请 advisory lock；
- migration 总计 apply once；
- 重复 apply 为零；
- checksum drift 拒绝；
- ledger 和临时表定向清理。

## 清理

脚本只操作显式 project name 的 Compose 资源。失败先写
artifacts/integration/<project>.log，再清理容器、网络和 volume。问题解决后日志由当前任务
定向删除。

人工清理必须给出 BlazorHyper-owned project name：

~~~powershell
.\eng\environment\stop-integration.ps1 -ProjectName blazorhyper-it-12345
~~~

脚本拒绝停止名称不以 blazorhyper- 开头的项目。
