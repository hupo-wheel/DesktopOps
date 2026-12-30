# P4-A / P4-B 远程执行测试指南

本目录保存 VM 集成测试的证据与自动生成的测试报告。测试代码位于 `tests/DesktopOps.Integration.Tests/`，远程执行封装位于 `src/DesktopOps.Infrastructure/Remote/`。

## 1. 架构概览

- `IRemoteExecutor`（Core）→ `WinRmRemoteExecutor`（Infrastructure）：通过本地 Windows PowerShell 发起 `New-PSSession`/`Invoke-Command`，结果以 Base64(JSON) + 标记回传。
- 凭据：DPAPI（CurrentUser）加密文件，默认 `%ProgramData%\DesktopOps\credentials\<name>.bin`；明文只在 PowerShell 子进程内解密，C# 代码只持有路径。
- 目标守卫：拒绝空目标、`localhost`/`.`/`127.0.0.1`/`::1`、本机名与本机 IP，杜绝命令落到开发机。
- 每次调用记录：目标主机、脚本名、脚本哈希、开始/结束时间、退出码、耗时、重试次数，失败含脱敏信息。

## 2. 启用与配置

1. 复制样例配置（该文件不入库）：

   ```powershell
   Copy-Item tests/TestSettings.sample.json tests/TestSettings.local.json
   ```

2. 环境变量优先于本地 JSON：

   | 变量 | 含义 |
   | --- | --- |
   | `DESKTOPOPS_TESTSETTINGS__VMENABLED` | `true` 启用 VM 用例 |
   | `DESKTOPOPS_RUN_VM_TESTS` | **必须为 `1`** 才真正执行 VM 集成测试；否则即使已启用 VM 也标记 Skip（防止普通 `dotnet test` 意外连接离线 VM 卡住） |
   | `DESKTOPOPS_VM_HOST` | 目标主机（必填，无默认值） |
   | `DESKTOPOPS_VM_PORT` | WinRM 端口，默认 5985 |
   | `DESKTOPOPS_VM_CREDENTIAL` | 凭据条目名，默认 `vm` |

3. 登记凭据（交互式，明文不落盘、不进仓库、不进日志）：

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/vm-credential.ps1 -Name vm
   ```

   `[VmFact]` 用例的跳过规则：未启用 `VmEnabled` 时标记 Skip 并提示配置；已启用但未设置 `DESKTOPOPS_RUN_VM_TESTS=1` 时也标记 Skip 并提示“请先确认一次性 VM 已开机并打好快照”；两者都满足但缺少主机或凭据时，夹具才会失败并给出配置指引。

## 3. 用例分级

| 分级 | 内容 | 执行 |
| --- | --- | --- |
| L1 只读 | 预检、指纹（驱动/软件/服务/卷）、运行时、CLI `--dry-run` 零连接 | 可直接运行 |
| L2 可逆写入 | 临时文件、HKCU/HKLM 测试键、临时 hive（reg load/add/query/unload），均含幂等复跑；断点续跑（强杀 CLI 后从 journal 继续） | 可直接运行，用例内自动清理 |
| L3 不可逆 | 分区/格式化/Apply-Image/BCD/WinRE | 仅计划，标记 Skip，P4-C 逐条审批后实装 |

L2 所有写入限定在 `%TEMP%\DesktopOpsSelfTest\<runId>`、`HKCU/HKLM\Software\DesktopOpsSelfTest\<runId>` 与临时挂载 `HKLM\DesktopOpsHiveTest_<id>` 命名空间内，运行后自动清理。

## 4. 运行

先构建，再按分级运行（同一时间只允许一台 VM；必须是打好快照的一次性 VM）：

```powershell
dotnet build DesktopOps.sln -c Debug

# 默认 dotnet test DesktopOps.sln 只跑单元测试；VM 用例要显式加开关才会连 VM
$env:DESKTOPOPS_RUN_VM_TESTS = '1'
dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L1"
dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L2"
```

跑完 VM 用例后可 `Remove-Item Env:DESKTOPOPS_RUN_VM_TESTS`，避免后续普通测试误连 VM。

断点续跑用例（L2-04）会以子进程方式启动 `DesktopOps.Cli.exe`，在 journal 记录第一步成功后强制终止进程树，再重跑并断言：

- journal 中已完成步骤 `attempts=1` 且被跳过；
- 目标机标记文件内容恰为 `one`、`three`（中间步骤不重复写入）。

## 5. 证据与报告

每次测试运行生成 `docs/testing/artifacts/<yyyyMMdd-HHmmss>/`：

| 文件 | 内容 |
| --- | --- |
| `env.json` | 目标主机、端口、凭据名、开发机信息 |
| `cases.jsonl` | 用例级结果（Passed/Failed/Aborted、耗时、说明） |
| `commands.jsonl` | 每次远程调用摘要 |
| `calls/<caseId>-NNN.json` | 逐次调用的脚本全文与结果 |

生成汇总报告（读取最新证据目录，写入 `docs/testing/P4-A-test-report.md`）：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/test-report.ps1
```

## 6. 人工 RDP 可视化验证

程序不自动驱动 RDP，以下步骤由人工执行：

1. `mstsc /v:172.16.20.10` 登录 VM，确认桌面正常、无异常弹窗。
2. 打开事件查看器，检查“Windows 日志 → 系统”无与测试时间段对应的错误。
3. 确认 `%TEMP%\DesktopOpsSelfTest` 无残留目录，`HKLM\Software\DesktopOpsSelfTest`、`HKCU\Software\DesktopOpsSelfTest` 无残留键。
4. 如执行过 hive 用例，确认 `reg query HKLM | findstr DesktopOpsHiveTest` 无遗留挂载。

## 7. 安全约束

- 凭据不得硬编码、不得写入仓库、不得出现在日志与报告；日志统一脱敏。
- 远程命令必须显式指定目标主机，守卫拒绝一切本机目标。
- 破坏性操作（分区、格式化、Apply-Image、BCD、WinRE）本阶段只生成计划并 `Skip`，真实执行留待 P4-C 逐条确认。
- 修改开发机 WinRM 客户端配置（TrustedHosts、认证方式）须先取得环境所有者批准。

## 8. P4-B 在线后配置测试

### 8.1 命令与三重闸门

```powershell
# 演练（默认安全路径）：18 步全部 dry-run，零写入
DesktopOps.Cli remote configure --target 172.16.20.10 --profile baseline --dry-run --journal-dir <dir> --evidence <dir>

# 实写（需显式 --allow-mutations；红线步骤还需逐条 --approve）
DesktopOps.Cli remote configure --target 172.16.20.10 --profile baseline --allow-mutations --approve B11-secedit-apply --journal-dir <dir> --evidence <dir>

# 回滚（消费 B01 备份）
DesktopOps.Cli remote rollback --target 172.16.20.10 --allow-mutations --journal-dir <dir> --evidence <dir>
```

| 闸门 | 规则 |
| --- | --- |
| 第 1 重 | `--dry-run` 与 `--allow-mutations` 二选一，缺省与非互斥均被 CLI 拒绝 |
| 第 2 重 | 红线步骤（如 B11 secedit 实写、B85 驱动注入、卸载类）必须 `--approve <stepId>`，支持 ID 前缀（如 `--approve B80-`） |
| 第 3 重 | 未获批准的步骤标记 Skipped，不发起任何远程调用 |

### 8.2 journal 通道隔离

dry-run 的 planId 追加 `-dryrun` 后缀（超长截断），与实跑 journal 分离：
演练成功记录不会导致实跑误跳过；B90 复核同理分通道执行。

### 8.3 用例分级（P4-B 部分）

| 用例 | 分级 | 内容 |
| --- | --- | --- |
| `P4B_L1_01` | L1 只读 | baseline 全流程 dry-run：18 步 Succeeded、快照 diff 为空、payload.dryRun 断言（只读步骤豁免） |
| `P4B_L1_02` | L1 只读 | 红线门控：full profile 未批准时 3 步全 Skipped 且零远程调用 |
| `P4B_L2_01` | L2 可逆写入 | apply 强杀续跑（journal 跳过已完成步骤）→ 幂等二跑（executedSteps=0）→ rollback 9 步 → 快照还原比对 |

L3（未来阶段）：分区/格式化/卸载系统组件等不可逆步骤，仅计划。

### 8.4 证据结构（P4-B）

每次 `remote configure/rollback --evidence <dir>` 输出：

| 文件 | 内容 |
| --- | --- |
| `report.json` | camelCase：generatedAtUtc / runName / profileId / target / dryRun / summary{calls,succeededCalls,failedCalls,changes,skippedItems,unverifiedSteps,rebootSteps} / steps[] / diff[] / journal{} |
| `report.html` | 中文「P4-B 配置报告」 |
| `calls\<NNN>-*.json` | 逐次远程调用：步骤 Id、脚本全文（已脱敏）、dryRun 标志、退出码、changes/skipped/verified |
| `journal\<planId>.json` | 断点续跑状态（Succeeded 步骤带 attempts） |

目标机侧备份/回滚原点：`C:\ProgramData\DesktopOps\state\p4b\backup`（secedit-before.inf、defaultapps-before.xml、reg\*.reg、LayoutModification.xml、state.json），由 `remote rollback` 消费。

## 9. P5-C PE 内引导部署测试

### 9.1 流程与命令

```powershell
# 主机端：校验计划并写暂存目录（deploy-plan.json + templates\diskpart\*.tpl）
# auto 模式使用独立自动机器密钥静默签发 BCD 授权信封（无 CNG 弹窗、无需密码），交互/非交互会话均可；也可显式传 --bcd-token <BCDSIG-v1...>
DesktopOps.Cli pe-guided prepare --staging D:\DesktopOpsPE --mode auto --disk 0 --windows-partition 3 --esp-partition 1 --capacity-gb 63 --index 1 --templates-root templates\diskpart

# 手动模式：先在交互桌面签发一张 ≤10 分钟有效的信封，PE 里手动粘贴
DesktopOps.Cli deploy bcd-authorize --plan D:\DesktopOpsPE\deploy-plan.json

# 主机端：注册一次性 PE 引导（见 P5-B）后重启入 PE，钩子 onBootFinished.cmd 调用：
DesktopOps.Cli.exe pe-guided --auto
```

pe-guided 三种模式：

| 模式 | 确认方式 | 行为 |
| --- | --- | --- |
| `manual` | PE 内人工键入四要素主确认串与主机端 CNG 签发的 `BCDSIG-v1...` 信封（先用 `deploy bcd-authorize --plan <计划>` 签发，≤10 分钟有效；最多 3 次） | 实跑部署链；重启由用户按键确认 |
| `auto` | 准备端把主确认串与 `BCDSIG-v1` 签名信封固化进计划（独立自动机器密钥 `DesktopOps-BcdApproval-Auto-v1` 静默签发，无 CNG 弹窗/密码；显式 `--bcd-token` 会按自动信任公钥 `security\bcd-trust-auto-v1.pub` 验签），PE 侧还需命令行 `--auto` | 实跑部署链；仅 `rebootOnSuccess=true` 时自动重启 |
| `probe` | 无需确认串/信封 | 仅 dry-run 渲染并回写 `deploy-result.json`，零变更不重启 |

### 9.2 闸门

- 非 WinPE 拒绝（退出码 NotPe）；非提权拒绝（Guard）；计划结构非法、确认串与四要素不匹配、`auto` 缺 `--auto`、旧口令 `BCD-OVERWRITE-OK`、信封过期/被改/换盘/换作业、信任公钥缺失或路径含重解析点一律 fail-closed（Guard，退出码 2）。
- 部署链 D08a：镜像位于待格式化分区时先递归复制整个介质树到非目标 Fixed 分区（剩余空间 > 镜像 + 1 GB）。
- 部署链 D09d：在 D09e 清旧 ESP BCD / D10 bcdboot 之前写入一次性消费账本（UEFI `S:\EFI\DesktopOps\bcd-approval-consumed.json`，Legacy `W:\DesktopOps\bcd-approval-consumed.json`）；同 job+plan 幂等，跨 job/plan 重放拒绝，写失败立即阻断。
- 部署链 D09e：UEFI 下 bcdboot 前删除 ESP 旧 BCD（修复部署后 0xc000000f）。
- 本地介质（计划未配置共享）时 D02 跳过 `net use`。

### 9.3 证据与报告

- 完整测试报告：`docs/testing/P5-C-test-report.md`
- 探针 E2E 证据：`artifacts/vm-evidence-p5c-probe/`；全量 E2E 证据：`artifacts/vm-evidence-p5c-full2/`
- 全量 E2E 脚本：`artifacts/pe-guided-full2-e2e.ps1`（快照 `P5C-pre-full2`，结束后还原并校验环境）

## 10. 端到端重装回归清单（PE 进度条 + 首登 + 部署后自动安装）

在一次性可重装虚拟机上按以下清单逐项核对并保存截图/JSON 证据；2026-12-30 已在 Win11 26H2、Win10 22H2、Win11 LTSC 2024、Win10 LTSC 2019 四套系统完成完整重装与 App v2 端到端回归，结果与证据见 [Full-Reinstall-Win10-Win11-test-report.md](Full-Reinstall-Win10-Win11-test-report.md)。`scripts/vm-full-reinstall.ps1` 封装了 `preflight|wizard|collect|restore|all` 夹具动作。

1. **准备**：VM 内构建 PE WIM（`pe build`，载荷包含当前 App 与 `payload\DesktopOps.Cli.exe`）→ 在 VM 内生成自动计划（`pe-guided prepare`，含 AppX 删除、优化默认组、首登脚本、部署后软件快照如 winpcap、install.wim）→ `pe boot register`。
2. **PE 进度条**：软重启进 WinPE 后钩子拉起 `pe-guided --auto --force`，录屏/截屏核对：
   - 行格式 `(n/8) [####----] NN% 动作 目标 (步号)`，8 个阶段依次推进，中文无乱码/截断；
   - 成功结束前不出现 `100%`，成功后输出完成结论并 10 秒重启；
   - 失败/阻断时进度冻结在当前值且没有 `100%`（可用单测 `PeGuidedProgressTests` 与真实 CLI 守门合验）；
   - 重定向输出（`> log.txt` 或钩子日志）只有干净整行、无 `\r` 覆盖残影。
3. **PE 证据回读**：`deploy-result.json`（succeeded/exitCode/blocked）、`hook-result.log`、暂存目录与 `X:\DesktopOps\progress.json` 心跳。
4. **新系统首登**：核对 `C:\ProgramData\DesktopOps\debloat\appx-summary.json`（via=system-task、remaining=[]、verified=true）、`debloat\optimize-summary.json`、`optimize\summary.json` 与 `optimize\first-logon.log`（all done、0 failed）。
5. **部署后自动安装**：`schtasks /query /tn DesktopOpsPostDeploy /xml` 可被 Win11 正常解析；首登自动打开 `DesktopOps.App.exe --route software --post-deploy` 并进入「软件安装」页 → 确认框 → 安装结果（成功数/失败数）→ 公共桌面与公共开始菜单快捷方式存在 → 任务与 `post-deploy.json` 均已自删。
6. **常见坑**：App 必须是自包含发布（否则纯净系统缺 .NET Desktop Runtime 会弹框失败）；首登清理文件多时 OOBE 可能停留 10 分钟以上，耐心等待后再判定失败。

## 11. manual 模式 CNG BCD 授权交互手测清单（仅一次性快照 VM）

> 为什么不能在开发机或普通单测里做：`CngKeyCreationOptions.MachineKey` + `ForceHighProtection` 会真的弹 Windows CNG 保护确认框，还会在机器级写入密钥和信任公钥；违反“只在一次性快照 VM 做系统级/交互验证”的约束。当前仓库的单测只用临时测试密钥（无 UI、不持久化）验证密码学、建钥策略参数、信任公钥与账本逻辑；**真实弹窗、真实 PE 验签/消费、跨重启账本需要在 VM 里人工按本清单验证并留档**。

> **当前验证状态（2026-12-30）**：自动化单测（Core / Infrastructure / App / CLI）已覆盖信封编解码与验签、CNG 建钥策略参数（人工 `ForceHighProtection` 与自动 `UIPolicy=null`）、信任公钥加载防护、消费账本、v1/v2 计划绑定、阶段/orchestrator 集成、非交互 auto 静默签发与 CLI 退出码。自动模式已在 Win11 26H2 / Win10 22H2 / Win11 LTSC 2024 / Win10 LTSC 2019 的完整重装 VM 回归中通过非交互自动签名与 PE 验签（见 [Full-Reinstall-Win10-Win11-test-report.md](Full-Reinstall-Win10-Win11-test-report.md)）；manual 模式真实 `ForceHighProtection` 建钥/签名弹窗、CNG 密码凭据、信任公钥/ACL、非交互失败关闭、旧口令与计划绑定负例、`deploy --stage deploy --dry-run` 的 D06 验签/拒绝矩阵已记录在 [CNG-BCD-approval-vm-checklist.md](CNG-BCD-approval-vm-checklist.md) 与 `artifacts/cng-bcd-approval-20261230-1220/`。

**前提**：一次性 VM 已开机并已打好快照（记录快照名）；VM 内以管理员（Windows 系统权限）账户、在可见交互桌面操作；准备好可回滚快照；证据目录建议 `docs/testing/artifacts/cng-bcd-approval-<yyyyMMdd-HHmmss>/`（只记录退出码、`icacls`、`keyId`、有效期和截图；**不要把未消费信封原文贴进公开证据**，它相当于一次性入场券）。

### 11.1 手工用例

| 用例 | 步骤 | 期望结果（正常/失败） |
| --- | --- | --- |
| manual CNG 首次建钥 + 取消 | 删除（或首次全新 VM 不存在）`C:\ProgramData\DesktopOps\security\bcd-trust-v1.pub`；在交互桌面运行 `DesktopOps.Cli deploy bcd-authorize --plan <manual 计划>`，在 Windows 安全中心“此应用需要创建加密密钥”弹窗点**取消** | 命令失败退出码 **2**；不打印信封、不写 `bcdApproval`/`bcdToken`、无部分授权；全新机器上信任公钥文件不应被当成成功产物（若已有密钥，取消也不输出信封）；记录 `BcdApprovalException` 提示文字 |
| manual CNG 首次建钥 + 批准 | 再运行同一 `manual` 计划命令，在“此应用需要创建加密密钥”弹窗**设置并确认密钥保护密码**（Windows 安全中心要求，DesktopOps 不保存）后点**确定**；之后每次签发在“需要凭据”弹窗输入该密码并点**允许** | 输出 `BCD 签名授权信封已签发`，打印计划哈希/作业/`keyId`/有效期至；`--out` 文件只有一行 `BCDSIG-v1...`；计划目录出现 72 字节 `security\bcd-trust-v1.pub`；`icacls` 显示只授权 Administrators 与 SYSTEM；manual 计划文件不固化信封（由 PE 内人工粘贴） |
| ForceHighProtection 生效 | 观察首次建钥/每次使用密钥是否确有交互提示（含设置/输入密码）；尝试用工具/脚本导出私钥（可选，仅验证被策略拒绝） | 有 Windows 安全中心保护窗口；私钥导出被拒绝（`ExportPolicy=None`），未出现“降级为可导出私钥/无 UI 密钥”分支 |
| `ExportPolicy=None` 下公钥可用 | 检查 `bcd-trust-v1.pub` 为 72 字节；对照日志/代码路径确认走了 `Export(EccPublicBlob)` 或公开参数回退；跑一次 PE 验签 | 无论走哪条路径，信任公钥都是合法 CNG ECC P-256 公钥并可验签通过 |
| 非交互会话行为 | 通过 WinRM/服务/重定向会话（非交互）分别运行 `pe-guided prepare --mode auto`（不给 `--bcd-token`）、`deploy bcd-authorize --plan <auto 计划>`、`deploy bcd-authorize --plan <manual 计划>` | auto 路径使用独立自动机器密钥静默签发成功（无 CNG 弹窗/密码），暂存 `security\bcd-trust-auto-v1.pub`；manual 路径无法弹 CNG 时不降级：`deploy bcd-authorize` 报人工模式需要可见交互桌面并退出码 **2**，不产生信封、不写部分授权 |
| 旧静态口令拒绝 | 在 CLI/PE 向导输入 `BCD-OVERWRITE-OK` | 报迁移错误“静态口令 BCD-OVERWRITE-OK 已废弃…”，fail-closed，不执行部署链 |
| 信封过期 | 签出一张信封，等超过 10 分钟（或手动将 VM 时钟前调后还原）在 PE/校验路径使用 | 校验失败，错误含“已过期”，Guard 退出码 2 |
| 篡改计划哈希 | 对 auto 计划签发信封后，修改计划任一参与哈希的字段（如卷标/容量）再在 PE 启动 | 拒绝（“哈希不匹配”/“计划哈希不一致”），不进入磁盘/引导步骤 |
| 换盘/换作业/换非可信密钥 | 将同一信封用于不同磁盘/分区/`jobId`，或用另一台机器/另一把测试密钥签出的信封配合当前信任公钥 | 拒绝（目标/作业/keyId/签名不匹配），Guard 退出码 2 |
| PE 验签通过 | 在快照 VM 内走一次真实 PE 引导（或等价端到端流程） | `deploy-result.json` 中 G03/D06 显示验签通过（keyId/有效期）；D09d 显示已写入消费账本；随后 D09e/D10 正常执行 |
| 一次性消费与重放 | 第一次真实跑完后查看账本 `S:\EFI\DesktopOps\bcd-approval-consumed.json`（UEFI）或 `W:\DesktopOps\bcd-approval-consumed.json`（Legacy）；同一 job+plan 模拟中断重试，再构造不同 job/plan 使用同一信封重放 | 同 job+plan 重试幂等（D09d 消息“同一作业重试：沿用已消费…”）；不同 job/plan 在 D09d 被拒绝，D09e/D10 未执行；账本损坏或路径不可写时同样在 D09d 阻断 |
| 信任公钥防护（可选） | 用目录联接/符号链接替换暂存 `security` 或其上级，或把公钥改成非 72 字节/随机字节 | 拒绝（提及重解析点/大小/公钥无效），Guard 退出码 2 |

### 11.2 证据归档与诚实标注

- 归档建议：`00-environment.txt`（whoami、`icacls`、文件大小、`Get-Item`）、`01-cancel.txt`（退出码与错误文案）、`02-approve-redacted.txt`（`keyId`、有效期、计划字段名/有效期，不贴原始信封）、`03-noninteractive.txt`、`04-legacy-rejected.txt`、`05-failures.txt`（过期/篡改/重放各一条）、`06-pe-result.json`（G03/D06/D09d 消息）、`07-screenshots/`（CNG 弹窗、PE 结果）；测试完成后把 VM 还原到快照。
- 在报告里明确写“通过/未通过/未执行”，并保留原始退出码；没有实际跑过的项不要写成已验证。代码级单测结果见 `BcdApprovalEnvelopeTests`、`BcdApprovalSecurityTests`、`DeployStageExecutorTests`、`PeGuidedTests` 等。
