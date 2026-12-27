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
   | `DESKTOPOPS_VM_HOST` | 目标主机（必填，无默认值） |
   | `DESKTOPOPS_VM_PORT` | WinRM 端口，默认 5985 |
   | `DESKTOPOPS_VM_CREDENTIAL` | 凭据条目名，默认 `vm` |

3. 登记凭据（交互式，明文不落盘、不进仓库、不进日志）：

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/vm-credential.ps1 -Name vm
   ```

   未启用 `VmEnabled` 时，所有 `[VmFact]` 用例在发现期标记为 Skip 并注明原因；启用但缺少主机或凭据时，夹具会失败并给出配置指引。

## 3. 用例分级

| 分级 | 内容 | 执行 |
| --- | --- | --- |
| L1 只读 | 预检、指纹（驱动/软件/服务/卷）、运行时、CLI `--dry-run` 零连接 | 可直接运行 |
| L2 可逆写入 | 临时文件、HKCU/HKLM 测试键、临时 hive（reg load/add/query/unload），均含幂等复跑；断点续跑（强杀 CLI 后从 journal 继续） | 可直接运行，用例内自动清理 |
| L3 不可逆 | 分区/格式化/Apply-Image/BCD/WinRE | 仅计划，标记 Skip，P4-C 逐条审批后实装 |

L2 所有写入限定在 `%TEMP%\DesktopOpsSelfTest\<runId>`、`HKCU/HKLM\Software\DesktopOpsSelfTest\<runId>` 与临时挂载 `HKLM\DesktopOpsHiveTest_<id>` 命名空间内，运行后自动清理。

## 4. 运行

先构建，再按分级运行（同一时间只允许一台 VM）：

```powershell
dotnet build DesktopOps.sln -c Debug
dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L1"
dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L2"
```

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
DesktopOps.Cli pe-guided prepare --staging D:\DesktopOpsPE --mode auto --disk 0 --windows-partition 3 --esp-partition 1 --capacity-gb 63 --index 1 --templates-root templates\diskpart

# 主机端：注册一次性 PE 引导（见 P5-B）后重启入 PE，钩子 onBootFinished.cmd 调用：
DesktopOps.Cli.exe pe-guided --auto
```

pe-guided 三种模式：

| 模式 | 确认方式 | 行为 |
| --- | --- | --- |
| `manual` | PE 内人工键入四要素主确认串与 `BCD-OVERWRITE-OK`（最多 3 次） | 实跑部署链；重启由用户按键确认 |
| `auto` | 准备端把确认串固化进计划，PE 侧还需命令行 `--auto` | 实跑部署链；仅 `rebootOnSuccess=true` 时自动重启 |
| `probe` | 无需确认串 | 仅 dry-run 渲染并回写 `deploy-result.json`，零变更不重启 |

### 9.2 闸门

- 非 WinPE 拒绝（退出码 NotPe）；非提权拒绝（Guard）；计划结构非法、确认串与四要素不匹配、auto 缺 `--auto` 一律 fail-closed。
- 部署链 D08a：镜像位于待格式化分区时先递归复制整个介质树到非目标 Fixed 分区（剩余空间 > 镜像 + 1 GB）。
- 部署链 D09e：UEFI 下 bcdboot 前删除 ESP 旧 BCD（修复部署后 0xc000000f）。
- 本地介质（计划未配置共享）时 D02 跳过 `net use`。

### 9.3 证据与报告

- 完整测试报告：`docs/testing/P5-C-test-report.md`
- 探针 E2E 证据：`artifacts/vm-evidence-p5c-probe/`；全量 E2E 证据：`artifacts/vm-evidence-p5c-full2/`
- 全量 E2E 脚本：`artifacts/pe-guided-full2-e2e.ps1`（快照 `P5C-pre-full2`，结束后还原并校验环境）

## 10. Win11 26H1 端到端回归清单（PE 进度条 + 首登 + 部署后自动安装）

在一次性可重装虚拟机（Win11 26H2 完整镜像已可用；同时补充 Win10 LTSC 2019 与 Win11 LTSC 2024）中验证时，按以下清单逐项核对并保存截图/JSON 证据：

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
