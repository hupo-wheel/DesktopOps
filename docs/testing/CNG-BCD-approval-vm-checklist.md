# CNG 弹窗与 PE 验签手测 Checklist（一次性快照 VM）

> **范围说明（2026-12-30 自动签名改造后）**：本清单针对 **manual 人工模式**（`DesktopOps-BcdApproval-v1` + `ForceHighProtection` CNG 弹窗、`bcd-trust-v1.pub`）。`auto` 自动模式已改为独立自动机器密钥 `DesktopOps-BcdApproval-Auto-v1`（`UIPolicy=null`）静默签发、`bcd-trust-auto-v1.pub` 隔离信任锚，无 CNG 弹窗/密码，其在非交互会话与真实 PE 中的验证见 [Full-Reinstall-Win10-Win11-test-report.md](Full-Reinstall-Win10-Win11-test-report.md)；本清单中涉及 auto 计划的旧描述仅作历史记录，执行手测时请以 manual 模式操作为准。

> 为什么要单独列 Checklist：`ForceHighProtection` 弹窗、机器级 CNG 密钥、真实 PE 验签与一次性消费账本属于**系统级/交互式**验证，自动化单测只能覆盖纯密码学、策略参数和模拟流程。手测必须在**一次性、已打好快照的测试 VM**里做，逐项打勾并留档，不能写成“已验证”之前先打勾。
>
> 相关文档：[security.md](../security.md) 2.2（机制与威胁边界）、[cli-reference.md](../cli-reference.md) 3.4（`deploy bcd-authorize`）、[testing/README.md](README.md) 第 11 节（测试说明与证据要求）。

> **本次手测结论（2026-12-30）**：在 `win10-22h2`（快照 `win10-22h2-verified`）完成 A1–A9、B1/B2/B4/B5/B7 及额外负例；**发现并修复 1 个产品缺陷（非交互 `bcd-authorize` 会挂起等待 CNG 弹窗）**，并确认 CNG 弹窗实际要求设置/输入密钥保护密码（非单纯“点确认”）；**B3 真实 PE 引导与 B6 App 最终确认本轮未执行**（见第 2 节）。证据目录：`artifacts/cng-bcd-approval-20261230-1220/`（均为脱敏内容，不含未消费信封原文）。

## 0. 测试前准备

- 测试对象：`win10-22h2`，快照 `win10-22h2-verified`；测试前已 revert 到该快照并开机，桌面已登录。
- 快照名：`win10-22h2-verified`（测试结束后已再次回滚并关机）。
- 证据目录：`artifacts/cng-bcd-approval-20261230-1220/`。
- 证据规则：只保存退出码、`icacls` 输出、文件大小、`keyId`、有效期、计划字段名与截图；**不要把未消费的完整信封原文贴到公开 Issue/文档**（它是一次性入场券，10 分钟内有效）。本次证据中所有 `BCDSIG-v1...` 信封均已打码。
- 约束：开发宿主机只负责复制文件/发 WinRM 命令/看截图；所有 CNG 签名、验签、账本与弹窗只发生在快照 VM 内。测试结束后回滚快照并关机。

### 0.1 测试环境记录

- [x] 记录 `whoami`、系统版本、当前桌面会话：`dpverify10\administrator`；Windows 10 Pro 19045；PowerShell 5.1.19041.6456；控制台会话 session 1 活跃（`explorer.exe` 运行，可显示交互桌面）；VM 内无 dotnet SDK（使用自包含发布的 CLI）。
- [x] 记录 `C:\ProgramData\DesktopOps\security\bcd-trust-v1.pub` 测试前不存在；CNG 密钥不存在。
- [x] 记录 `C:\DesktopOpsPE`、暂存目录测试前不存在；C: 可用约 69.6 GB。
- 详细记录：`00-environment.txt`。

## 1. 主机端 CNG 签发与信封（A 组）

### A1 首次建钥 + 取消不发信封（通过）

- [x] 删除（或确认不存在）`C:\ProgramData\DesktopOps\security\bcd-trust-v1.pub`。
- [x] 在可见交互桌面运行（先准备 `manual` v2 计划）：
  ```powershell
  C:\dops-cng-test\cli\DesktopOps.Cli.exe deploy bcd-authorize --plan C:\dops-cng-test\stage-manual-v2\deploy-plan.json --out C:\dops-cng-test\out\a1\token.txt
  ```
- [x] 出现 Windows 安全中心保护窗口（**实际文案**：标题 `Windows 安全中心` / 主标题“此应用需要创建加密密钥” / 密钥名称 `DesktopOps BCD 覆盖授权` / 描述“为即将格式化目标分区并重建引导的部署计划签发一次性 BCD 授权信封。”，并要求输入**创建密码**与**确认密码**）。
- [x] 点**取消**（无法只点确认，必须设置并确认密码才能确定）。
- 实测结果：
  - [x] 退出码 **2**；stdout 错误：`BCD 授权签发失败：CNG 签名失败（可能用户取消、当前会话无法显示确认界面或密钥受保护）：拒绝访问。`；未打印信封。
  - [x] `token.txt` 不存在；计划文件未写入 `bcdApproval`（manual 计划 `bcdApproval` 缺失、`bcdToken`/`authorization` 为 null）；无部分授权。
  - [x] 全新机器上没有生成 `bcd-trust-v1.pub`（本机与暂存目录都不存在）。
- 额外验证（已有密钥后取消）：用 auto 计划再次运行，弹出“Windows 安全中心 → 需要凭据 / 若要允许此应用访问你的私钥，请输入密码”，点“不允许” → 退出码 **2**，同一个错误文案；`token.txt` 不存在；已有信任公钥未被破坏。
- 证据：`A1-dialog-0.png`（首次建钥弹窗截图）、`a1-summary.txt`、`a1-stdout-redacted.txt`、`a1b-summary.txt`、`a1b-dialog-0.png`、`a1b-stdout-redacted.txt`、`A1-uia-diag.txt`。

### A2 首次建钥 + 批准签发（通过）

- [x] 再次运行同一命令，在弹窗中设置并确认密钥保护密码（测试用口令仅用于一次性 VM，DesktopOps 未保存/未记录密码），点“确定”。
- 实测结果：
  - [x] 退出码 **0**，输出包含 `BCD 签名授权信封已签发`、计划哈希、作业标识、公钥 `keyId`、有效期至、信任公钥路径、信封文件路径。
  - [x] `token.txt` 只有一行 `BCDSIG-v1.<payload>.<signature>`：长度 **696** 字符、3 段、无 `=` 填充；payload 为 schemaVersion=1/action=BCD-OVERWRITE/disk=0/winPart=3/espPart=1/bootMode=auto；签名解码为 **64** 字节；有效期恰好 10 分钟（issued 2026-12-30T04:26:15Z → expires 2026-12-30T04:36:15Z）；`keyId=95b825542ac0309a83ef8ca71aba0261ac3462ee207e949e6cb38edb0242de46`。
  - [x] 本机 `C:\ProgramData\DesktopOps\security\bcd-trust-v1.pub` 存在且 **72 字节**；计划目录 `stage-manual-v2\security\bcd-trust-v1.pub` 存在且 **72 字节**（magic `ECS1`，cbKey=32，8+32+32=72）。
  - [x] `icacls`：本机文件及父目录、暂存文件及父目录均只授权 `NT AUTHORITY\SYSTEM:(F)/(OI)(CI)(F)` 与 `BUILTIN\Administrators:(F)/(OI)(CI)(F)`，无 Users 写权限。
  - [x] `manual` 计划文件未被写入信封（`bcdApproval` 缺失、`bcdToken`=null、`authorization`=null、`planSha256` 保持不变）；auto 计划写回 `bcdApproval.token` 并由 Final 校验通过（见 A6）。
- 证据：`a2-dialog-0.png`（弹窗截图）、`a2-summary.txt`、`A2-verify.txt`（注：其中文件级正则对 `bcdToken`/`authorization` 键名的命中来自 null 字段，以 `A2-plan-check.txt` 逐字段核对为准）、`A2-plan-check.txt`、`a2-stdout-redacted.txt`（信封已打码）、`a2-uia.txt`。

### A3 私钥不可导出 / 公钥回退路径（通过）

- [x] 检查代码路径：签名使用固定机器密钥名 `DesktopOps-BcdApproval-v1`、KSP `MicrosoftSoftwareKeyStorageProvider`、`ExportPolicy=None`、`ForceHighProtection`、`MachineKey`、`CngKeyUsages.Signing`（单测 `CngKeyPolicy_Uses_ForceHighProtection_NoExport_MachineKey` 通过）。
- [x] VM 观测：首次建钥后 `C:\ProgramData\Microsoft\Crypto\Keys` 仅新建 1 个密钥容器（1220 字节，mtime 2026-12-30T12:26:15），`icacls` 仅授权 SYSTEM 与 Administrators；未导出/落盘任何私钥材料。
- [x] 信任公钥为合法 CNG ECC P-256 公钥 blob（72 字节：`ECS1` + cbKey=32 + X + Y），可被后续 `deploy --stage` 验签使用（B1/B2）。
- 说明：未在 VM 里执行私钥导出攻击（会弹密码且无必要；代码/单测确认无“降级为可导出密钥/无 UI 密钥/接受旧口令”分支，`Export(EccPublicBlob)` 失败时只回退公开参数构造公钥 blob）。
- 证据：`A3-key-policy.txt`、`B4-unit-tests.txt`（含 `CngKeyPolicy...` 与 `BuildPublicKeyBlobFromParameters_Matches_Cng_Export`）。

### A4 长有效期/非法参数拒绝（通过，单测覆盖）

- [x] 单测 `BcdApprovalEnvelopeTests.Validity_Longer_Than_Ten_Minutes_Is_Rejected_At_Creation` 通过；`CngBcdApprovalService.SignCore` 对 `Validity <= 0` 或 `> 10 分钟` 抛 `BCD 授权有效期必须大于 0 且不超过 10 分钟。`。
- 说明：VM 未单独复跑（CLI 无传入自定义有效期参数；与检查项说明“单测覆盖”一致）。
- 证据：`B7-build-test.txt`；代码位置：`src/DesktopOps.Infrastructure/Security/CngBcdApprovalService.cs`。

### A5 非交互会话失败关闭（通过，修复后复测）

- 首次实测（发现缺陷）：在 WinRM（session 0，无交互桌面）运行 `deploy bcd-authorize` 时，进程**挂起等待 CNG 弹窗**（弹窗被转到 session 1 的 CredentialUIBroker），不会失败退出；已修复为签名前检查交互会话并在无桌面/重定向会话直接退出码 2。
- [x] 修复后 WinRM 非交互运行：
  ```powershell
  C:\dops-cng-test\cli\DesktopOps.Cli.exe deploy bcd-authorize --plan C:\dops-cng-test\stage-manual-v2\deploy-plan.json --out C:\dops-cng-test\out\a5-token.txt
  ```
  退出码 **2**，错误：`BCD 授权签发失败：非交互会话无法显示 CNG 确认弹窗：请在已登录的可见交互桌面运行 deploy bcd-authorize（或在交互桌面用 pe-guided prepare --mode auto 签发）；不会降级为静态口令，也不会在无桌面会话内挂起等待。`；`a5-token.txt` 不存在；计划未改动。
- [x] `pe-guided prepare --mode auto` 不带 `--bcd-token`（非交互）：
  退出码 **2**，错误：`prepare 未完成：非交互会话无法显示 CNG 确认弹窗：请提供 --bcd-token <BCDSIG-v1...>（先在交互桌面运行 deploy bcd-authorize --plan <计划文件> 签发），不会降级为静态口令。`；暂存目录未创建。
- 修复：`src/DesktopOps.Cli/Commands/BcdApprovalCli.cs` 新增 `IsInteractiveConsole`（用户交互 + SessionId≠0 + 输入输出未重定向），`DeployCommands.RunBcdAuthorizeAsync` 在调用 CNG 前检查；单测 `BcdAuthorize_Interactive_Requires_Visible_Desktop` 覆盖 5 种组合。
- 证据：`A5-A7b-noninteractive-legacy.txt`、`a1-cng-prompt.png`、`B7-build-test.txt`。

### A6 非交互会话用显式 `--bcd-token` 通过（通过，等价路径说明）

- [x] 交互式 `pe-guided prepare --v2 --mode auto`（不带 `--bcd-token`，触发 CNG 弹窗）：弹出“Windows 安全中心 → 需要凭据 / 若要允许此应用访问你的私钥，请输入密码”窗口，输入 A2 设置的密码并点“允许” → 退出码 **0**；生成 auto 计划：`jobId=deploy-20261230-122947`、`mode=auto`、`planSha256=9a2b1b757adda224df15cf4c537c63fe2d8c439ff477a92b524bd4525174d639`、`confirmToken=DEPLOY-R-0-3-WINDOWS-63`；写入了 `authorization` 与 `bcdApproval.token`，并暂存 `security\bcd-trust-v1.pub`。
- [x] 用 auto 计划的真实 CNG 信封在非交互会话运行 `deploy --stage deploy --dry-run --bcd-token <信封> --bcd-public-key <暂存信任公钥> --bcd-plan-sha256 <计划哈希> --bcd-job-id <作业号> ...`（B1b）：D06 为 `Planned`（dry-run 校验通过），证明显式 `--bcd-token` + 信任公钥验签路径可用。
- [x] 显式 token 负例（`pe-guided prepare --v2 --mode auto --bcd-token <属于其他上下文的信封>`）：退出码 **2**，暂存目录未创建（计划绑定拒绝）；旧口令负例见 A7。
- 说明：`prepare` 每次都会生成新的 `jobId`/`generatedAtUtc` 参与计划哈希，无法预先签出与“未来一次 prepare 生成计划”完全同上下文的信封，因此 `prepare --bcd-token` 的“同上下文正例”未能用 CLI 端到端复跑；该分支由 `PeGuidedTests` 的 v1/v2 prepare 测试与 `DeployStageExecutorTests` 的预检/执行测试覆盖，VM 侧通过交互式 prepare（CNG 弹窗出信封+写回）与 B1/B1b 显式 token 验签覆盖。
- 证据：`a6-prepare-auto-summary.txt`、`a6-prepare-auto-dialog-0.png`、`a6-prepare-auto-stdout-redacted.txt`、`a6-prepare-auto-uia.txt`、`B1b-auto-stage.txt`。

### A7 旧静态口令拒绝（通过）

- [x] `pe-guided prepare --mode auto --bcd-token BCD-OVERWRITE-OK`（v1/v2 均测）：退出码 **2**，错误含 `静态口令 BCD-OVERWRITE-OK 已废弃：请使用 CNG 签发的 BCDSIG-v1 签名授权信封（deploy bcd-authorize 签发）。`；暂存目录未创建。
- [x] `deploy --stage deploy --dry-run --bcd-token BCD-OVERWRITE-OK ...`：D06.confirm-tokens 为 `Blocked`，消息含同一迁移错误；报告 `blocked=true`、退出码 **3**（另有 D04 非 PE 阻断），未执行任何磁盘动作。
- 证据：`A5-A7b-noninteractive-legacy.txt`、`B2-stage-rejections-utf8.txt`（`CASE legacy`）。

### A8 计划/信封绑定负例（过期、篡改、换盘/作业、换密钥）（通过）

在 VM 内用 `deploy --stage deploy --dry-run` 逐项传入同一真实信封并只改一个上下文参数，D06 全部 `Blocked`（退出码 3，含 D04 非 PE 阻断；无磁盘动作）：

- [x] **过期**：等待 A2 信封超过 10 分钟后（UTC 04:36:34）复跑 → `确认串/授权信封不匹配：BCD 授权信封已过期，请重新签发。`
- [x] **计划哈希不一致**：改 `--bcd-plan-sha256` → `BCD 授权信封绑定的计划哈希不一致：计划已被修改或信封来自其他计划。`
- [x] **换盘**：`--disk 1` → `主确认串期望 DEPLOY-R-1-3-WINDOWS-63；BCD 授权信封绑定的目标磁盘/分区与当前计划不一致。`
- [x] **换分区**：`--windows-partition 4` → `主确认串期望 DEPLOY-R-0-4-WINDOWS-63；BCD 授权信封绑定的目标磁盘/分区与当前计划不一致。`
- [x] **换作业**：改 `--bcd-job-id` → `BCD 授权信封绑定的作业标识（jobId）不一致。`
- [x] **换引导模式**：`--boot-mode uefi` → `BCD 授权信封绑定的引导固件模式与当前计划不一致。`
- [x] **篡改签名**：改动信封末尾 1 个字符 → `BCD 授权信封签名校验失败（内容被篡改或非可信密钥签发）。`
- [x] **非可信密钥**：用另一把合法 P-256 公钥（72 字节，主机侧用纯 Node 生成、不在宿主机 CNG 建钥）作为 `--bcd-public-key` → `BCD 授权信封的 keyId 与可信公钥不一致。；BCD 授权信封签名校验失败（内容被篡改或非可信密钥签发）。`
- [x] **计划被改（哈希校验）**：`DeploymentPlanHasher`/`DeploymentPlanTests` 覆盖计划字段被改后 `计划哈希不匹配`；VM 侧通过“换 planSha 上下文”实测计划绑定拒绝。
- 证据：`B2-stage-rejections-utf8.txt`、`A8-expired.txt`、`B7-build-test.txt`。

### A9 信任公钥防护（通过）

- [x] `--bcd-public-key` 指向不存在路径 → `未找到 BCD 授权信任公钥（...）：请重新 prepare 或先签发 BCD 授权信封。`
- [x] 71 字节文件 → `BCD 授权信任公钥长度必须为 72 字节（CNG ECC P-256 公钥 blob），实际 71 字节。`
- [x] 72 字节随机内容（非法曲线点） → `BCD 授权信任公钥不是合法的 CNG 公钥 blob：参数错误。`
- [x] 目录联接（`mklink /J trust-link ...\stage-manual-v2\security`）指向合法公钥路径 → `BCD 授权信任公钥路径目录不得包含重解析点：C:\dops-cng-test\out\trust-link`
- [x] 单测 `TrustAnchor_Load_Rejects_ReparsePoint_Directory`、`TrustAnchor_Load_Rejects_Missing_Size_And_Invalid_Blob` 通过。
- 证据：`B2-stage-rejections-utf8.txt`、`A9-trust-anchor.txt`、`B4-unit-tests.txt`。

## 2. PE 验签与一次性消费（B 组）

> 说明：若采用“模拟 PE 验签”路径，使用 `deploy --stage deploy --dry-run` 在 VM 内触发同一套验签逻辑但不格式化；若条件允许，再按 [pe-firpe.md](../pe-firpe.md) 走真实 PE 引导并在 `deploy-result.json` 核对。两项都要如实标注“已跑/未跑”。

### B1 阶段链验签（真实 CNG 信封，dry-run 零变更）（通过，非 PE 环境 D04 预期阻断）

- [x] 用 A2 签发的 manual v2 计划真实信封运行 `deploy --stage deploy --dry-run --bcd-token ... --bcd-public-key ... --bcd-plan-sha256 ... --bcd-job-id ... --confirm-token DEPLOY-R-0-3-WINDOWS-63 ...`（并在 B1b 用 auto 计划真实信封重跑）。
- 实测结果：
  - [x] `D06.confirm-tokens = Planned`，消息 `dry-run 校验通过（执行时须再次提供）。`（**注意**：`deploy --stage` 的步骤列表从 D00 开始，没有 G03 步骤；G03 是 `PeGuidedOrchestrator` 在进入阶段链前的外层门，只在真实 PE/orchestrator 运行时出现，本轮未跑真实 PE）；dry-run 消息不打印 keyId（真实执行态才会输出 `主确认串与 BCD 签名授权信封均校验通过（keyId=...，有效期至 ...）` 并 D06 缓存自 G03 逻辑，见单测）。
  - [x] `D09d.bcd-approval-consume = Planned`；`D08.format`、`D09.apply-image`、`D10.bcdboot` 均仅为 `Planned`（未执行，零变更）。
  - [x] 报告 `blocked=true`、`exitCode=3`，唯一 Blocked 步骤是 `D04.env-check`（`非 PE 环境：拒绝执行部署（退出码 3）`）——这是普通 Windows VM 的预期守门，不是 BCD 验签失败。
  - [x] 报告/日志不含私钥；证据中的信封已打码，未保存完整信封原文。
- 证据：`B1-stage-dryrun.txt`、`B1-steps.txt`、`B1b-auto-stage.txt`。

### B2 阶段链拒绝矩阵（通过）

- [x] 用 A7/A8/A9 的负例（旧口令、过期、换计划哈希、换盘、换分区、换引导模式、篡改签名、非可信密钥、缺失/71 字节/非法 72 字节信任公钥、目录联接）逐一传给 `deploy --stage deploy --dry-run`：
  - 全部用例 `D06.confirm-tokens = Blocked`（消息见 A7/A8/A9 原句）；报告 `blocked=true`、退出码 **3**（因普通 VM 的 D04.env-check 也阻断；D06 之外无磁盘步骤执行）。
  - `D08.format` / `D09.apply-image` / `D09d` / `D10.bcdboot` 仅处于 `Planned`（dry-run 渲染），未执行任何变更。
- 证据：`B2-stage-rejections-utf8.txt`（UTF-8 可读）、`B2-stage-rejections.txt`（原始输出）。

### B3 真实 PE 引导（**未执行**）

- [ ] 构建 PE WIM 并注入当前 `DesktopOps.Cli.exe` 载荷，准备 `--v2 --mode auto` 计划并用真实 CNG 信封签名。
- [ ] `pe boot register` 后优雅关机/重启进入 PE，钩子调用 `pe-guided --auto`。
- 未执行原因：真实 PE 引导需要重建 PE WIM 注入载荷并执行整盘格式化/写入引导（属于全量破坏性部署），本轮补充测试聚焦 CNG 弹窗、主机/阶段验签与拒绝矩阵；快照 VM 虽可回滚，但未在本轮展开 PE 镜像注入与重启全流程。因此 `deploy-result.json` 的 G03 真实验签输出与 D09d 真实账本落盘**没有实跑证据**，仍需在专项 PE E2E 中验证。

### B4 一次性消费账本幂等与重放拒绝（通过，单测覆盖；真实 PE 账本未跑）

- [x] 单测 10/10 通过（`BcdApprovalSecurityTests`）：
  - `ConsumptionStore_FirstWrite_Is_Idempotent_For_SameJob`（同一 job+plan+nonce 首次写入/同作业重试幂等）
  - `ConsumptionStore_Rejects_CrossJob_And_CrossPlan_Replay`（跨作业/跨计划重放拒绝）
  - `ConsumptionStore_SameJob_NewNonce_Overwrites_Ledger`（同一作业新信封覆盖账本）
  - `ConsumptionStore_Corrupt_Or_Incomplete_Ledger_FailsClosed`（损坏/不完整账本 fail-closed）
  - `ConsumptionStore_WriteFailure_FailsClosed_Without_Leftovers`（写失败 fail-closed 且无残留）
- [x] 阶段预检测试（`DeployStageExecutorTests`，本次复跑共 30 测试通过）：D09d 在 D09e/D10 之前，账本重放阻断时 `bcdboot` 不被调用，账本路径不可写阻断，消息含“同一作业重试：沿用已消费的 BCD 授权记录（幂等）”/“拒绝跨作业/跨计划重放”。
- 未做：真实 PE 中 D09d 落盘到 `S:\EFI\DesktopOps\bcd-approval-consumed.json` / `W:\DesktopOps\bcd-approval-consumed.json`（随 B3 未执行，不宣称已验证）。
- 证据：`B4-unit-tests.txt`、`B5-unit-tests.txt`。

### B5 手动模式 PE 提示（通过，单测覆盖；真实 PE 控制台未跑）

- [x] `PeGuidedTests` 相关测试通过（本次 `PeGuidedTests`+`DeployStageExecutorTests` 共 30 测试全部通过）：
  - `Manual_Prompt_Does_Not_Display_Legacy_Static_Token`：提示不再显示固定答案 `BCD-OVERWRITE-OK`，只提示主确认串与 BCDSIG-v1 信封。
  - `Manual_Mode_Rejects_Legacy_Static_Token_At_Prompt`：输入旧口令被拒。
  - `Manual_Mode_Fails_After_Three_Token_Mismatches`：3 次失败后阻断，摘要包含 `确认串校验失败（含 BCD 签名授权信封...）`。
  - `Manual_Mode_Passes_Typed_Tokens_To_Chain`：主确认串 + 有效信封一次通过并透传链。
- 未做：真实 PE 控制台中的手工交互提示（随 B3 未执行；正常 Windows VM 中 `pe-guided` 会先被非 PE 守门拒绝，无法进入提示）。
- 证据：`B5-unit-tests.txt`。

### B6 App 最终确认 / 路径边界（**未执行**，可选）

- [ ] 未做 App 最终确认的 UI 自动化测试（WinUI 主窗口 + 系统 CNG 保护窗口叠加）。App/PeDeployService 单测与 A 组 CLI 覆盖签名/取消路径；本轮已把 App 文案更新为“Windows 安全中心首次设置/确认保护密码、之后输入密码并允许”（`PeDeployStrings.xaml`）。

### B7 构建与单测复核（通过）

- [x] `dotnet build DesktopOps.sln --no-restore`：**0 警告 0 错误**（资源/UI 改动后重新构建通过）。
- [x] `dotnet test DesktopOps.sln --no-build`：
  - Core **734** 通过
  - Infrastructure **1429** 通过
  - App **8** 通过
  - CLI **15** 通过（含新增非交互会话判定单测）
  - Integration **17 跳过 0 失败**（VM 用例需显式开关）
- 说明：VM 内无 dotnet SDK，B7 在开发宿主机执行；VM 内单测式验证用自包含 CLI 与定向 `dotnet test` 筛选（B4/B5）完成。
- 证据：`B7-build-test.txt`、`B4-unit-tests.txt`、`B5-unit-tests.txt`。

## 3. 测试结论与问题修复记录

| 项 | 结果（通过/失败/未执行） | 证据文件 | 备注/修复 |
| --- | --- | --- | --- |
| A1 首次建钥取消 | 通过 | `A1-dialog-0.png`、`a1-summary.txt`、`a1b-summary.txt` | 首次建钥弹窗要求设置/确认密码；点取消/不允许退出码 2，无信封/无信任/计划不变 |
| A2 首次建钥批准 | 通过 | `a2-dialog-0.png`、`a2-summary.txt`、`A2-verify.txt`、`A2-plan-check.txt` | 退出码 0；token 696 字符/3 段/无填充/签名 64 字节；信任公钥 72 字节 + ACL 仅 Admin/SYSTEM；manual 计划未写回（`bcdToken`/`authorization` 为 null、`bcdApproval` 缺失） |
| A3 私钥不可导出/公钥 | 通过 | `A3-key-policy.txt`、`B4-unit-tests.txt` | 新建唯一密钥容器 1220 字节且 ACL 仅 Admin/SYSTEM；`ExportPolicy=None` 策略单测通过；未导出私钥 |
| A4 非法有效期 | 通过（单测） | `B7-build-test.txt` | `Validity_Longer_Than_Ten_Minutes_Is_Rejected_At_Creation` 通过；VM 未单独复跑 |
| A5 非交互失败关闭 | 通过（修复后） | `A5-A7b-noninteractive-legacy.txt` | **发现缺陷**：WinRM 下 `bcd-authorize` 挂起；已加交互会话守门并复测退出码 2，无文件产生 |
| A6 显式 `--bcd-token` | 通过（等价路径） | `a6-prepare-auto-*`、`B1b-auto-stage.txt` | 交互 prepare auto 经 CNG“需要凭据”密码弹窗签发成功；显式 token 正例经 stage dry-run 验证；prepare 显式 token 同上下文正例受新 jobId 限制，由单测覆盖 |
| A7 旧口令拒绝 | 通过 | `A5-A7b-noninteractive-legacy.txt`、`B2-stage-rejections-utf8.txt` | prepare v1/v2 退出码 2；stage dry-run D06 Blocked（退出码 3 含 D04 非 PE） |
| A8 绑定负例 | 通过 | `B2-stage-rejections-utf8.txt`、`A8-expired.txt` | 过期/计划哈希/盘/分区/作业/引导模式/篡改签名/非可信密钥全部 D06 Blocked |
| A9 信任公钥防护 | 通过 | `B2-stage-rejections-utf8.txt`、`A9-trust-anchor.txt` | 缺失/71 字节/非法 72 字节/目录联接均拒绝并给出明确原因 |
| B1 G03/D06 真实验签 | 通过（dry-run） | `B1-stage-dryrun.txt`、`B1-steps.txt`、`B1b-auto-stage.txt` | manual/auto 真实信封 D06 Planned；D04 非 PE 预期阻断退出码 3；D08/D09/D10 仅 Planned 零变更；G03 仅真实 PE/orchestrator 外层出现，未实跑 |
| B2 G03 拒绝矩阵 | 通过 | `B2-stage-rejections-utf8.txt` | 全部负例 D06 Blocked；未执行磁盘/引导步骤 |
| B3 真实 PE 引导 | 未执行 | — | 需 PE WIM 注入与整盘破坏性部署全流程；本轮未展开，G03 真实验签输出/D09d 真实账本仍需专项 E2E |
| B4 消费账本幂等/重放 | 通过（单测；真实账本未跑） | `B4-unit-tests.txt` | 10/10 账本与安全测试通过；D09d 阶段预检测试 30 通过；真实 PE 账本落盘随 B3 未执行 |
| B5 手动模式提示 | 通过（单测；真实 PE 未跑） | `B5-unit-tests.txt` | 不显示旧口令、旧口令拒绝、3 次失败 Guard、有效信封透传均通过；真实 PE 控制台未跑 |
| B6 App 最终确认 | 未执行（可选） | — | WinUI + CNG 弹窗叠加未自动化；App 文案已更新为密码弹窗说明 |
| B7 构建/单测 | 通过 | `B7-build-test.txt` | 0 警告 0 错误；Core 734 / Infra 1429 / App 8 / CLI 15 通过；Integration 17 skipped |

| 编号 | VM 实测现象 | 根因 | 修复提交/文件 | 复测结果 |
| --- | --- | --- | --- | --- |
| 1 | WinRM（session 0）运行 `deploy bcd-authorize` 时命令一直挂起，不退出也不报错 | 签名前没有检查当前会话是否具备可见交互桌面；CNG 弹窗被转到 session 1 的 CredentialUIBroker 等待输入 | `src/DesktopOps.Cli/Commands/BcdApprovalCli.cs` 新增 `IsInteractiveConsole`；`src/DesktopOps.Cli/Commands/DeployCommands.cs` 签名前守门；`tests/DesktopOps.Cli.Tests/CliParsingAndExitCodeTests.cs` 新增 5 组判定测试 | 复测退出码 2，提示“非交互会话无法显示 CNG 确认弹窗…”，无 token/信任文件产生；单测 15/15 通过 |
| 2 | CNG `ForceHighProtection` 弹窗实际不是简单确认框：首次要求设置并确认“创建密码/确认密码”，之后每次要求输入密码（“需要凭据”）并点“允许/不允许” | 检查清单与文档原先写成“点确认/批准”，未说明 CNG 密钥保护密码 | 更新 `docs/security.md` 2.2、`docs/quickstart.md` 6.5、`docs/cli-reference.md` 3.4、`docs/failure-recovery.md`、`docs/pe-firpe.md`、`README.md`、`docs/testing/README.md` 第 11 节与 App 文案 `src/DesktopOps.App/Strings/PeDeployStrings.xaml` | 按真实弹窗重跑 A1/A2/A6 全部通过；截图留档 `A1-dialog-0.png`、`a2-dialog-0.png`、`a6-prepare-auto-dialog-0.png` |
| 3 | App 手动模式提示仍写“BCD 覆盖确认码”，与现行 `BCDSIG-v1` 签名信封不一致 | 旧口令时代文案残留 | 同第 2 项修改 `PeDeployStrings.xaml` `PeDeploy.ModeManualHint` | 重新 `dotnet build` 0 警告 0 错误 |
| 4 | 清单原先假设 `deploy --stage` 有 G03 步骤且 dry-run 会显示 keyId/缓存自 G03 | G03 是 orchestrator 外层门，阶段链只有 D06；dry-run 不打印 keyId | 更新本 checklist：明确 B1 在普通 VM 的 dry-run 实际输出与 D04 非 PE 预期阻断；真实 G03/真实账本留待 B3 专项 E2E | 已按实际输出记录，未夸大 |

## 4. 清理与回滚

- [x] 取消任何测试用计划任务（`DopsCng*-a1/a1b/a2/a6*` 已在收集阶段注销；一次性 `DopsOneShot-*` 已注销）；结束测试 CLI 进程（`Get-Process DesktopOps.Cli` 无残留）。
- [x] 将 VM 回滚到快照 `win10-22h2-verified` 并关机：`vmrun -T ws list` 确认 `Total running VMs: 0`，`revertToSnapshot ... win10-22h2-verified` 退出码 0。
- [x] `docs/testing/README.md` 第 11 节与本 checklist 状态同步；未执行的 B3/B6 明确保留“未执行”，未写成已验证。
- [x] 证据目录脱敏自检：证据中不包含完整未消费 `BCDSIG-v1` 信封（均已打码；完整 token 仅存在于测试期间 VM 内部临时文件，快照已回滚）。
