# P4-A 远程执行测试报告（自动生成）

- 生成时间：2026-12-09 10:30:06
- 证据目录：`C:\mihoyo\Vibe Coding\docs\testing\artifacts\20261209-102913`
- 目标主机：172.16.20.10:5985（凭据条目 vm）
- 开发机：YUEHAICLIENT02 / hupo

## 汇总

| 通过 | 失败 | 中止 | 远程调用 |
| --- | --- | --- | --- |
| 11 | 0 | 0 | 17 |

## 用例明细

| 用例 | 标题 | 结果 | 耗时(s) | 远程调用 |
| --- | --- | --- | --- | --- |
| L2-03 | 临时 hive 注入（reg load/add/query/unload）与幂等复跑 | Passed | 5.8 | 3 |
| L2-01 | 临时文件写入与幂等复跑 | Passed | 5.0 | 3 |
| L2-02 | HKCU/HKLM 测试键写入与幂等复跑 | Passed | 5.7 | 3 |
| L2-04 | 断点续跑（强杀 CLI 后从 journal 继续） | Passed | 16.9 | 2 |
| L1-01 | 连通性自检（只读预检） | Passed | 2.1 | 1 |
| L1-03 | 驱动清单只读采集 | Passed | 2.7 | 1 |
| L1-05 | 服务清单只读采集 | Passed | 2.6 | 1 |
| L1-07 | CLI run-plan --dry-run 零连接 | Passed | 0.1 | 0 |
| L1-02 | 系统指纹（驱动/软件/服务/卷） | Passed | 2.9 | 1 |
| L1-06 | 运行时与 App SDK 检测 | Passed | 2.1 | 1 |
| L1-04 | 已安装软件只读采集 | Passed | 2.6 | 1 |

## 复现命令

```powershell
dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L1"
dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L2"
powershell -File scripts/test-report.ps1
```

## 证据文件

- `env.json`：目标主机与开发机环境快照
- `cases.jsonl`：用例级结果记录
- `commands.jsonl`：每次远程调用摘要（目标、脚本名、退出码、耗时）
- `calls/`：逐次调用的脚本全文与结果
## 过程问题与修复（自查自修记录）

本轮实跑过程中出现并已修复的 3 个问题：

| # | 现象 | 根因定位 | 修复 |
| --- | --- | --- | --- |
| 1 | L2-02 二次运行 `skipped=false`（注册表值丢失） | WinRM 会话内 PowerShell registry provider（New-ItemProperty 等）写入不持久：键保留、值丢失；本地交互式会话无法复现，`reg.exe` 验证持久 | `RemoteProbeScripts.BuildRegistrySelfTest` / `BuildCleanup` 全部改用 `reg.exe add/query/delete`（证据：`artifacts/20261209-102353/calls/L2-02-*`） |
| 2 | L2-04 读取 markers 时 `lines` 元素为 Object，`GetString()` 抛异常 | `Get-Content` 返回的 String 被附加 ETS 属性（`PSPath/PSDrive/ReadCount` 等），`ConvertTo-Json` 将带属性字符串序列化为 `{value, PSPath, ...}` 对象（证据：`artifacts/20261209-102607/calls/L2-04-001.json`） | 目标机文件读写统一改 .NET API：`[IO.File]::ReadAllLines / AppendAllText / WriteAllText / ReadAllText`，输出纯净字符串数组 |
| 3 | L1-04 / L1-07 断言初次不匹配 | `softwareTop` 为字符串数组而非对象数组；dry-run 输出字段为 `dryRun` 而非 `dry-run` | 修正测试断言后通过 |

经验结论：在目标机（VM）上执行写入/回读时，优先使用 `reg.exe` 与 `[IO.File]` 等确定性 API，避免依赖 PowerShell provider 与 ETS 装饰对象参与 JSON 序列化。
