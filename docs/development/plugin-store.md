# Plugin Store 运维合同

> 状态：N4 实现基线  
> 日期：2026-08-28

## 1. 目标

Plugin Store 把已签名 zplugin 包转换为可恢复的生产 composition。它不替代
PluginGenerationManager，而是为其提供经过重新验证的精确 profile 与 runtime source。

## 2. 目录

~~~text
plugin-store/
├─ .store.lock
├─ trust/
│  └─ <signer>.pem
├─ archives/
│  └─ <plugin>/<version>/<content-hash>.zplugin
│                               └─ .sha256 companion
├─ stages/
│  └─ <plugin>/<version>/<content-hash>/
├─ profiles/
│  └─ <revision>.json
├─ active.json
├─ last-known-good.json
└─ incoming/
~~~

Archive 与 stage 以 plugin ID、version、expanded content hash 为不可变地址。Store 不在原位
修改已安装内容。Archive 另有 SHA-256 companion，doctor 和 Host startup 同时验证 archive
字节与 expanded stage。

## 3. 信任

~~~powershell
z plugin trust add company.release .\company-release-public.pem --store .\plugin-store
z plugin trust list --store .\plugin-store
z plugin trust remove company.release --store .\plugin-store
~~~

Signer 使用稳定 ID。加入 trust store 时会解析 PEM 并重新导出 canonical
SubjectPublicKeyInfo，而不是原样复制未经验证的文本。

Production install 要求：

- ECDSA-P256-SHA256；
- signer 已在 trust store；
- generated source fingerprint；
- manifest 与 entry assembly/type 匹配；
- content hash 匹配；
- 文件数、expanded bytes、扩展名与 native policy 通过；
- 无 path traversal、symlink 或 reparse point。

## 4. 安装和 profile

~~~powershell
z plugin install .\orders.zplugin --entry orders --enable --store .\plugin-store
z plugin list --store .\plugin-store
z plugin inspect orders --store .\plugin-store
z plugin disable orders --store .\plugin-store
z plugin enable orders --store .\plugin-store
z plugin upgrade orders .\orders-2.0.zplugin --store .\plugin-store
~~~

每次 profile mutation：

1. 获取进程内 gate；
2. 获取跨进程 .store.lock；
3. 写新的不可变 profile revision；
4. 将当前 active 写为 last-known-good；
5. 使用同目录临时文件原子替换 active pointer。

Profile 只保存 entry ID、plugin ID、version、content hash、enabled 和 JSON configuration。
Manifest 从 stage 读取并重新验证。

## 5. 回滚和恢复

~~~powershell
z plugin rollback --store .\plugin-store
z plugin doctor --store .\plugin-store
~~~

手工 rollback 交换 active 与 last-known-good，便于运维人员在两个已验证 revision 间切换。

Host startup 的自动恢复不同：active profile 读取、签名、archive、stage 或 manifest 验证失败
时，只把 active 指回 last-known-good，不会把失败的 active 覆盖到 last-known-good。

Recover 删除由崩溃留下的 .tmp 后验证 active pointer；它不删除 archive、stage、profile、
volume 或其他不明确归属的数据。

Doctor 检查：

- active 与 last-known-good pointer；
- 所有历史 profile 的 schema 和唯一 entry ID；
- 每个 profile 引用的 archive digest；
- stage manifest/profile identity；
- package hash、generated manifest 和 signer；
- orphan .tmp。

## 6. Host

Production Host 从配置读取：

~~~text
BlazorHyper:PluginStore=<absolute-or-content-root-relative-path>
~~~

Host 将 enabled entries 转换为 PluginProfileEntry 和 PluginAssemblySource，使用
PluginApplyOptions.ProductionDefault 激活。Development 继续使用项目 watcher 和 immutable
build stages，不混用生产 Store。

## 7. 边界

- Store 不是不可信代码沙箱；
- 禁止在 stage 内热改 DLL 或资源；
- disable 撤销 runtime contribution，但不删除 archive 或业务数据；
- lease 未 drain 的 generation 由 runtime 持有，Store 不抢先删除；
- 当前基线保留所有历史 profile/package；未来 GC 必须以 active/LKG/lease 引用图为依据，
  不能按目录时间直接删除。
