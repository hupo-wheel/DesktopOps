# P4-B 在线后配置测试报告

- 生成时间：2026-12-09
- 目标主机：172.16.20.10:5985（凭据条目 vm；Windows 10 19045 专业工作站版）
- 开发机：YUEHAICLIENT02 / hupo
- VM 前置快照：`P4B-before-20261209-104756`（L2 实写前创建，经批准）

## 汇总

| 通过 | 失败 | 跳过 | 说明 |
| --- | --- | --- | --- |
| 3 | 0 | 0 | L1×2（dry-run 零写入、红线门控零调用）+ L2×1（实写/续跑/幂等/回滚/快照还原） |

## 用例明细

| 用例 | 分级 | 内容 | 结果 | 耗时 | 证据目录 |
| --- | --- | --- | --- | --- | --- |
| P4B_L1_01 | L1 只读 | baseline 全流程 dry-run：18 步 Succeeded、journal `-dryrun` 通道、report.json/html 生成、快照 diff 为空、payload.dryRun 断言（只读步骤豁免） | Passed | 53s | `artifacts/20261209-114155/p4b/l1-01`（回归；首跑见 `20261209-111522`） |
| P4B_L1_02 | L1 只读 | 红线门控：full profile 未批准时 B71/B72/B89 全部 Skipped 且 calls 目录为空 | Passed | 0.4s | `artifacts/20261209-114155/p4b/l1-02` |
| P4B_L2_01 | L2 可逆写入 | apply 强杀续跑（journal 跳过已完成步骤、attempts==1）→ 幂等二跑（executedSteps=0、skippedByJournal=18）→ rollback 9 步 → dry-run 快照前后 `BeEquivalentTo`（locale/power/shell/services/registryValues/drivers/software）；apply 段实测 22 项真实变更、24 次远程调用零失败 | Passed | 79s | `artifacts/20261209-114020/p4b/l2-01`（apply+幂等）、`l2-02`（回滚 9 步）、`l2-02-verify`（回滚后快照） |

## 测试范围与闸门

- 本轮实写（已批准）：安全基线 secedit（B11）、区域与语言、时区、时间同步、隐私遥测（注册表+服务）、开始布局、默认关联、电源与休眠、Windows Update 策略。
- 仅计划 + dry-run（红线门控，未批准不执行）：软件安装、驱动安装、可选功能、OEM 卸载、WU 安装。
- 三重闸门：CLI `--dry-run` 与 `--allow-mutations` 二选一；红线步骤 `--approve <stepId>`（前缀匹配）；dry-run journal 以 `-dryrun` 后缀与实跑隔离。
- 破坏性步骤（分区/格式化/Apply-Image/BCD/WinRE）本轮不涉及，留待 P4-C 逐条确认。

## 复现命令

```powershell
dotnet build DesktopOps.sln -c Debug
dotnet test tests/DesktopOps.Integration.Tests --filter "FullyQualifiedName~P4B_L1"
dotnet test tests/DesktopOps.Integration.Tests --filter "FullyQualifiedName~P4B_L2"
```

## 证据结构

- `p4b/l1-01|01-02|l2-01/env.json`：目标主机与开发机环境
- `calls/<step>-NNN.json`：逐次远程调用（脚本 SHA256/长度、退出码、attempts、changes/skipped/verified）
- `commands.jsonl`：调用摘要流
- `p4b/l1-01/report.json|html`：P4-B 配置报告（camelCase / 中文 HTML）
- journal：`%TEMP%\DesktopOpsP4B\<case>\journal\<planId>.json`（实跑与 `-dryrun` 双通道）

## 过程问题与修复（自查自修记录）

| # | 现象 | 根因定位 | 修复 |
| --- | --- | --- | --- |
| 1 | L1-01 "文件名或扩展名太长" | WinRM 包装脚本内联 payload Base64 超出 CreateProcess 32767 命令行限制（约 12.2K 脚本文本） | 新增 `BuildWrapperFileScript`：payload 先写本地临时 `.ps1`（UTF-8），包装脚本 `[IO.File]::ReadAllText` 读取；`WinRmRemoteExecutor` 在 finally 删除临时文件 |
| 2 | L1-01 B00 "系统找不到指定的注册表项或值" | PS 5.1 在 `$ErrorActionPreference='Stop'` 下原生命令 stderr 即触发 NativeCommandError（`2>$null` 无效，PS7 才修复） | Helpers 增加 `Invoke-Capture`/`Invoke-CaptureMerged`（函数内 EAP=Continue，返回 ExitCode+Output），全量替换 Base/Apply/Rollback 中 reg/pnputil/w32tm/dism/powercfg 的容错调用 |
| 3 | L1-01 断言 "dryRun=false" 失败 | B00/B88/B91 为只读步骤，payload 无 dryRun 语义 | 测试加只读豁免列表；调用记录带 Name 供断言 |
| 4 | L2 B01 "系统找不到指定的注册表项或值"（14s） | `reg export` 导出不存在的策略键，stderr 触发终止错误 | B01 导出循环改 `Invoke-Capture`，失败记入 absentRegExports（回滚时按"恢复为不存在"处理） |
| 5 | L2 B11 secedit 退出码 1（用法回显） | `AUDITSYSTEM` 不是 secedit `/configure` 合法区域（合法：SECURITYPOLICY/GROUP_MGMT/USER_RIGHTS/REGKEYS/FILESTORE/SERVICES） | `SeceditTemplate.Areas` 移除 AUDITSYSTEM（[Event Audit] 段由 SECURITYPOLICY 覆盖） |
| 6 | L2 B11 secedit 退出码 3 | `/overwrite` 会交互询问"导致数据库现有记录丢失…[y/n]"，WinRM 无 stdin 等效回答否 | configure 命令加 `/quiet`（B11 与 RB-secedit 同步） |
| 7 | B11 复核漂移隐患 | [Event Audit] 键名 `AuditLogon` 非官方键（应为 `AuditLogonEvents`），导出比对永不通过 | 模板与回读校验同步改为 `AuditLogonEvents` |
| 8 | L2 B30 w32tm 退出码 -2147023834（0x80070426 服务未启动） | W32Time 初始 demand 且未运行，`w32tm /config` 要求服务已启动 | 真实执行分支先 `sc.exe start W32Time`（Invoke-Capture 容忍已在运行），休眠 2s 再配置 |
| 9 | B90 复核 B51 漂移隐患 | 默认关联探针比对 B01 过期备份，实跑导入后备份不变 → 必报漂移 | 探针改为 DISM `/Export-DefaultAppAssociations` 导出当前关联到 TEMP，按 tokens 判定；conformant → Skip |
| 10 | B90 复核 B11 漂移隐患 | B11 探针原无条件 Add-Change | 探针改为 `secedit /export` 到 TEMP 逐项比较，conformant → Skip |
| 11 | L2 RB-region "无法将项 'Remove-WinUILanguageOverride' 识别为 cmdlet" | 该 cmdlet 并不存在（官方文档 404；International 模块仅 Get/Set 版本）。Win10 上清空 override 的受支持方式是 `Set-WinUILanguageOverride` 无参数（文档 Example 2：置为 null） | 回滚脚本改无参 `Set-WinUILanguageOverride`；在 VM 上可逆验证（置空→Get 返回 null→恢复 zh-CN） |
| 12 | L2 快照还原不全：回滚后 WU 策略键残留 | `reg import` 只做合并覆盖，不删除 P0（备份时）不存在的键；B01 已记录 `absentRegExports`（4 个键完全不存在）但回滚未消费 | `Restore-RegExport` 改为：有备份 → `reg delete /f` 后 `reg import`（整键精确还原）；无备份 → 探测键存在则删除；payload 由 `regExportIds` 扩展为含 hive/key 的三元组 |
| 13 | L2 RB-telemetry 退出码 1，stderr="操作成功完成" | `reg.exe import` 成功消息写入 stderr，PS 5.1 `$ErrorActionPreference='Stop'` 下触发 NativeCommandError 终止（同问题 2 陷阱，新代码遗漏包装） | import 改 `Invoke-Capture` 包装并检查其 ExitCode |
| 14 | 回滚 dry-run 纯净性缺陷 | RB-power 的 `powercfg /setacvalueindex` 在 `-not $dryRun` 守卫之外，dry-run 也会写目标机 | 移入守卫内并用 `Invoke-Capture` 包装 |
| 15 | L2 快照比对前提不成立 | 断言"回滚后 == apply 前 B00 快照"要求测试起点即备份原点 P0；跨轮失败累积的状态漂移（override、服务、WU 键等已被早期轮次改写）使等值不成立 | 以修好的 rollback 先将 VM 还原至 P0（9 步全绿，抽查 uiOverride=null/布局已删/WU 键缺失/服务与电源恢复），再跑完整 apply→rollback 周期；VMware 快照 `P4B-before-20261209-104756` 未动用，保留备查 |

经验结论：

- WinRM 非交互会话下，凡涉及交互确认的原生命令（如 secedit `/overwrite`）必须加静默开关（`/quiet`）。
- 目标机初始服务状态不能假设（W32Time demand 停止）；配置类命令前显式启动依赖服务并容忍"已运行"返回码。
- PS 5.1 下原生命令的 stderr 一律走 `Invoke-Capture` 包装，不得依赖 `2>$null`。
- dry-run 与实跑 journal 必须分通道（`-dryrun` 后缀），否则演练记录会污染断点续跑。
