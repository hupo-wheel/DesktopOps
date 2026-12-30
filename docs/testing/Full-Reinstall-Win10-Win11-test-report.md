# Win10 / Win11 完整重装测试报告

- 日期：2026-12-30
- 结论：**四套系统的核心重装与 App v2 端到端闭环均已通过**（CLI 自动签名 + PE 一键部署 + 自动首登桌面，集成 L1/L2 14/14）。Win11 26H2（安装 + 暂不安装两条分支）、Win10 22H2、Win11 LTSC 2024、Win10 LTSC 2019 均完成 App v2 端到端：向导 → PE 自动验签 → 新系统首登自动优化（66/66、93/93、92/92）→ 部署后软件确认框 → 实际安装 Node.js v26.15.1（或暂不安装）→ 运行时标记与一次性任务自删 → 状态/日志/事件日志核对无产品相关 Critical/Error。报告中发现的三个产品问题（`desktop.ini` 默认显示、BCD 二次确认被跳过、ISO 来源无法直达版本选择）已在后续修复并补单测（见第 11 节）；离线挂载深检与夹具脚本 `collect` 端到端复跑仍未执行，不影响四套系统主验收结论。

## 1. 自动签名改造

- 自动模式使用独立机器密钥 `DesktopOps-BcdApproval-Auto-v1`（`MachineKey` / `Signing` / `ExportPolicy=None` / `UIPolicy=null`），信任锚为 `security\bcd-trust-auto-v1.pub`。
- 人工模式保留 `DesktopOps-BcdApproval-v1` 与 `ForceHighProtection`，信任锚为 `security\bcd-trust-v1.pub`。
- 自动路径（`pe-guided prepare --mode auto`、App 自动 prepare/注册、`deploy bcd-authorize` 自动签发）在非交互会话下直接签出 `BCDSIG-v1` 信封并暂存自动信任锚，无 CNG 弹窗、无密码输入。人工路径行为不变并 fail-closed。
- 单测新增：自动模式策略无 `UIPolicy`、自动/人工信任锚路径隔离、AutoLogon 断言；`BcdApprovalSecurityTests`、`UnattendGeneratorTests`、`FirpeInjectorTests`、`P4BScriptsTests` 等目标单测通过。
- 构建：`dotnet build DesktopOps.sln -c Release` 0 错误、0 警告。

## 2. 集成测试 L1 / L2

- 首次在 Win11 26H2 保护快照上运行 `Tier=L1|Tier=L2`：13 通过、1 失败（`P4B_L2_01_Apply_Resume_Idempotent_Rollback`）。
- 根因：`P4BScripts` 的 `RB-secedit` 回滚直接用 `secedit /export` 生成的 `secedit-before.inf` 再导入；Win11 导出的 `[Privilege Rights]` 含本地化重复主体 `SeServiceLogonRight = *S-1-5-80-0,受限服务\所有受限服务`，`secedit /configure /areas USER_RIGHTS` 返回退出码 1（日志：`任务已结束，但有错误`）。
- 修复：`P4BScripts.Rollback.cs` 在恢复前把 `[Privilege Rights]` 中可解析的主体名统一翻译为 SID 并去重，生成规范化的 `rollback-secedit.inf`（同时去除重复 BOM），再执行 `secedit /configure`。新增单测 `BuildRollback_Secedit_Normalizes_Privilege_Principals_To_Sids`。
- 复测：还原干净快照后重跑整套 L1/L2，**14/14 全部通过**（耗时约 5 分钟）。证据位于 `docs/testing/artifacts/` 对应时间戳目录。

## 3. Win11 26H2 专业版

### 3.1 核心重装（CLI 自动链路）

- 基线：UEFI + GPT，磁盘 80GB，分区 1 ESP 0.3GB、分区 3 Windows 78.7GB；安装 ISO 挂载为 D:。
- 非交互 WinRM 下 `pe-guided prepare/register` 成功（自动信任锚、无 CNG 弹窗）；定制 FirPE WIM 约 791MB。
- PE 完成格式化、应用镜像、引导重建，新系统经 OOBE 自动登录 Administrator 进入桌面。证据：`artifacts/fullreinstall-20261230/evidence/win11-26h2/shots/r2-01.png` ～ `r2-07.png`。
- 缺陷与修复：第一轮 OOBE 停在“同意个人数据跨境传输”；根因是 `UnattendGenerator` 未生成 `AutoLogon`，空密码 Administrator 无法无人值守首登。已在 oobeSystem 增加 `AutoLogon`（LogonCount=1、Administrator）并补测试。

### 3.2 App v2 流程（已推进至部署后软件确认框，未完全通过）

- 修复前 App 向导 → 执行中心在“校验 FirPE 安装环境载体”失败；根因是 `FirpeInjector.OpenSourceAsync` 对 ISO 挂载盘符错误去掉冒号（`F:` → `F\`），导致 `BOOT/11PEX64.WIM` 等必备文件全部判定缺失。修复为 `ResolveMountRoot`（保留盘符冒号并规范为 `F:\`），新增单测并重新发布 App。
- 环境约束：该 VM 基线只有目标分区 C: 与 1GB 恢复分区，没有 ≥8.5GB 的非目标数据分区，v2 介质落位（StageMedia）失败并提示需要数据分区或外接盘。测试期间临时挂载了 12GB 数据盘并格式化为 F:（测后已删除）。
- 首次使用修复后的 App 完整走通向导：镜像校验 → 版本/磁盘探测 → Administrator → 软件清单 20 项 → 确认页 9/9 检查通过 → 最终确认 → 执行中心预检/unattend、FirPE 载体校验、载荷注入、介质与部署后载荷落位（`F:\DesktopOpsMedia\DesktopOpsApp`，软件 20 项）、生成部署计划并自动注册引导、PE 自动部署与自动首登均成功；证据：`evidence/win11-26h2/shots/ui-21.png` ～ `ui-29.png`、`v2-01.png` ～ `v2-17.png`。
- 为补充部署后软件/任务自删取证进行了第二轮复跑（修复 App + 临时 12GB 数据盘 F: + 首登探针准备）：
  - 首次复跑时 App 由测试定时任务启动（10 分钟执行上限），在完成向导与 PE 载荷注入阶段被任务计划器结束，留下已挂载的 FirPE ISO 与已挂载 DISM 镜像；清理挂载并重试后恢复。此为测试夹具问题，非产品缺陷。
  - 清理后点击“重试”，App 依次通过载体校验、注入载荷、落位介质、生成计划并自动进入 PE 自动部署，未再单独观察到“写入一次性 PE 引导”的第二次确认点击（仅有初始最终确认），该交互与界面文案的一致性建议产品侧复核。
  - PE 内 `pe-guided --auto --force` 完成格式化、应用镜像（截图时 94%）、bcdboot 与 unattend 阶段；重启进入新系统后 OOBE 自动走完“启动服务 / 准备就绪 / 正在检查更新 / 你好”，自动登录 Administrator 进入桌面，证据（新归档）：`docs/testing/artifacts/20261230-full-reinstall/win11-26h2-appv2/01-pe-apply-94.png` ～ `05-oobe-hello.png`。
  - 首登后出现“DesktopOps 系统优化进行中”等待窗口，约 3 分钟后自动重启；重启后 DesktopOps 自动打开「软件安装」页（tab 标题“软件安装”，显示“已选 20 项 / 共 76 项”“尚未开始安装”“已检测 1 项可更新”），随后自动弹出「部署后软件安装」确认框，列出 20 项预勾选软件并提供“确认并开始安装 / 暂不安装”两个按钮，证据：`06-firstlogon-optimization.png`、`07-postdeploy-software-page.png`、`08-postdeploy-confirm-dialog.png`。
  - 观察到的 UI 异常：新系统桌面出现两个名为 `desktop.ini` 的可见图标；建议后续排查首登优化/桌面图标处理逻辑。
- **仍未验证**：新系统无 WinRM/RDP/VMware Tools，宿主会话无法向 VMware 客户机注入键鼠，且当前 `vmcli MKS sendKeySequence/sendKeyEvent` 测试未能驱动客户机焦点；因此未实际点击“确认并开始安装”或“暂不安装”，未核对实际安装一个小体积运行库的结果、`DesktopOpsPostDeploy`/`post-deploy.json` 自删、`postlogon/state.json`、`first-logon.log` 与事件日志。该部分仍标记为**未执行/未验证**，不能判定完整通过。
- 证据截图：`evidence/win11-26h2/shots/ui-21.png` ～ `ui-29.png`，`v2-01.png` ～ `v2-17.png`，以及 `docs/testing/artifacts/20261230-full-reinstall/win11-26h2-appv2/01..08`。

### 3.3 探针取证轮（App v2 部署后软件安装与自删闭环，2026-12-30 17:20–17:50）

目的：补齐 3.2 的未验证项（首登状态文件、实际点击部署后软件确认框、安装结果、任务/`post-deploy.json` 自删、事件日志）。

- 测试夹具：从干净快照 `pre-fullreinstall-20261230` 启动，重新挂接 12GB 临时数据盘（F:）；在 App 准备阶段用首登探针（仅测试用，写入 `C:\dops\probe.ps1`）让新系统开启 WinRM 5985 并创建本地管理员 `dopsprobe`（密码仅存宿主 DPAPI 凭据 `dopsprobe.bin`，未输出明文）；同时把暂存的 `post-deploy.json` 快照的 `selectedIds` 改成单条 `nodejs`，使弹窗只列 1 项，便于验证真实安装与自删。
- 夹具缺陷（非产品缺陷）：探针注入方式是在暂存的 `firstlogon\*.ps1` 顶部前置探针调用；协调脚本 `desktopops-postlogon.ps1` 首行为 `param(...)`，前置调用导致 PowerShell 解析失败，协调脚本无法 `-Register`，首登后停留在“DesktopOps 系统优化进行中”等待窗口。处理：在客户机删除注入的探针前置行与 `probe.ps1`，以 Administrator 交互身份重新执行协调脚本 `-Register`；随后 `DesktopOpsPostLogon` 任务正常运行并完成全部 66 步。**说明：本轮首登优化是由夹具手动重新注册触发，不是 unattend FirstLogon 自动注册触发；自动触发链路已在 3.2 轮验证。** 探针通道未在宿主做任何 WinRM/TrustedHosts/防火墙/SMB 改动（宿主 WinRM TrustedHosts 不含新系统 DHCP IP，改用本地 venv 的 pywinrm NTLM 客户端连接；临时打开的 VMware Workstation GUI 仅用于查看，已关闭）。
- 关键时间线与结果：
  - PE：17:23 进入 PE（DHCP 主机名 `WindowsPE`），`pe-guided --auto --force` 自动模式验签通过（console 显示 `auto 模式：主确认串由计划固化，BCD 签名授权信封验签通过`），应用 install 映像 28%→98% 后自动重启；截图 `01-pe-start.png` ～ `03-pe-apply-98.png`。
  - 新系统：OOBE 自动走完并自动登录 Administrator（主机名 `DESKTOP-7UM5PIE`，DHCP 172.16.20.97），版本 `Windows 10 Pro build 26300.10251 (26H2)`；截图 `04-new-os-boot.png`、`05-oobe-ready.png`。
  - 首登清理与优化：首登清理报告 `cleanup-report.json` 记录 `DesktopOpsFirstLogon` 已完成（unattend 删除等）；修复夹具后 66/66 步全部 `exit=0`，`postlogon\state.json` 为 `status=Completed`、`completedSteps=66/66`、`error=null`，`completedAtUtc=2026-12-30T09:42:29Z`；`postlogon\postlogon.log` 末行 `all steps completed; scheduling reboot`；`optimize\first-logon.log` 168 行且以 `all done` 结束；优化完成约 10 秒后系统自动重启。
  - 部署后软件确认框：重启后 App 自动打开「软件安装」页（“已选 1 项 / 共 76 项”），弹出「部署后软件安装」确认框，列出 `[将安装] Node.js（LTS）`，按钮“确认并开始安装 / 暂不安装”；截图 `06-postdeploy-confirm-nodejs.png`。确认框弹出前 `DesktopOpsPostDeploy` 任务已被 App 删除（首次启动时删除，符合设计）。
  - 实际点击“确认并开始安装”（客户机内以 Administrator 交互会话运行 UIA 脚本）：应用日志记录 `msiexec.exe /i C:\ProgramData\DesktopOps\cache\software\nodejs\node-v26.15.1-x64.msi /qn /norestart`，退出码 0、耗时 6.5s；随后 `software.postdeploy.finished` 记录 `installed=1, skipped=0, failed=0, manual=0, rebootRequired=false, markerDeleted=true`。界面显示“部署后软件安装完成：成功 1、跳过 0、失败 0、需手动 0。”；截图 `07-postdeploy-installed.png`。
  - 文件级核对：`C:\Program Files\nodejs\node.exe` 存在（100,523,336 字节，`node --version` = `v26.15.1`）；缓存 MSI 35.1MB；`C:\ProgramData\DesktopOps\post-deploy.json` 已删除（False）；计划任务 `DesktopOpsPostDeploy`、`DesktopOpsPostLogon` 均不存在；`DesktopOpsPostDeploy` 删除后无残留。
  - 事件日志核对（系统/应用近 40 分钟 Critical/Error）：System 15 条（Service Control Manager 7023、Windows Firewall 2042、DistributedCOM 10001/10010、TPM-WMI 1801、SCM 7030 等），Application 5 条（Security-SPP 8198），无任何条目指向 DesktopOps.App/Cli 或软件安装进程；无产品导致的 Critical/Error 证据。
  - 证据目录：`docs/testing/artifacts/20261230-full-reinstall/win11-26h2-probe-verified/`（截图 01–07、等待窗口 UI 树、安装后软件页 UI 树、`postlogon-state.json`、`postlogon.log`、`first-logon.log`、`optimize-summary.json`、`cleanup-report.json`、`app-log.jsonl`、`final-summary.txt`、`event-log-errors.txt`）。
- 仍未验证/观察项：
  - “暂不安装”分支本轮未点击，已在 3.4 轮补测通过：实际点击“暂不安装”后应用仅记录 `software.postdeploy.cancelled`（`selectedCount=1, markerDeleted=true`），`C:\ProgramData\DesktopOps\post-deploy.json` 与 `DesktopOpsPostDeploy` 任务已删除，未安装 Node.js。
  - 观察到的问题复现：新桌面仍有可见 `desktop.ini` 图标（`07-postdeploy-installed.png` 左下）；写入 BCD 前仍未见第二次确认弹窗（点击最终确认后直接准备并进入 PE），与界面文案不一致，建议产品侧复核。
  - 探针轮因夹具前置注入导致首登优化非自动触发（已由 3.2 轮覆盖），本轮 `state.json`/`first-logon.log` 是夹具修复后产物；修复方式与原始 broken 协调脚本样本保留在 `artifacts/fullreinstall-20261230/`（`fixture-broken-coordinator.ps1`）；3.4 轮已改为仅注入 step-001 并验证自动触发。

### 3.4 “暂不安装”分支与自动首登优化复跑（2026-12-30 18:35–19:03）

目的：覆盖计划三.7 的“暂不安装”分支；并在修复探针夹具（仅向 `desktopops-postlogon-step-001.ps1` 注入探针调用，不再改动协调脚本首行）后复跑，验证首登优化自动触发。

- 夹具：从干净快照 `pre-fullreinstall-20261230` 启动 Win11 26H2 VM，临时重新挂接 12GB 数据盘（`nvme0:1`，旧系统 F:，新系统识别为 D:）；旧系统挂载 26H2 ISO 为 D:，App 安装于 `C:\Program Files\DesktopOps`，FirPE ISO 位于 `C:\dops\FirPE.iso`。首登探针（仅测试用）按 3.3 约定创建本地管理员 `dopsprobe` 并开 WinRM 5985；夹具监视脚本把介质快照 `post-deploy.json.selectedIds` 改为 `nodejs`（仅 1 项，便于验证分支，日志见 `fixture-watcher-log.txt`）。宿主仍用本地 venv 的 pywinrm 直连新系统 DHCP IP 172.16.20.97，未改宿主 WinRM/防火墙/TrustedHosts/SMB。
- 向导：来源 `D:\sources\install.wim`（7.97GB 复制并校验）→ 目标 磁盘 0 / 分区 3（78GB）/ ESP 0:1 → 用户名留空使用内置 Administrator → 软件清单 76 项 → 确认页安装环境来源选择 ISO 并填 `C:\dops\FirPE.iso`，重新检查 9/9 通过 → 开始执行 → 10 秒倒计时后确认开始重装。执行中心完成预检、FirPE 载体校验、载荷注入、介质落位（`F:\DesktopOpsMedia\DesktopOpsApp`，软件 20 项）与部署计划生成；自动进入 PE，`pe-guided --auto --force` 自动模式验签通过（keyId=`7418f4b7…`），磁盘 0 Windows 分区 3、ESP 1、索引 4，应用 install 映像 25% 时截图 `01-pe-auto-sign-verified-25pct.png`。`deploy-result.json`：`mode=auto`、`succeeded=true`、`blocked=false`、`exitCode=0`、`errors=[]`（generatedAtUtc 2026-12-30T10:47:56Z）。
- 新系统与自动首登优化：新系统 `Microsoft Windows 11 专业版` build 26300.10251（26H2），主机名 `DESKTOP-U9N48Q5`，首登 Administrator；介质快照位于 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json`（`selectedIds=nodejs`）。探针就绪记录 `probe-ready 2026-12-30T18:52:21+08:00 user=Administrator`；`DesktopOpsPostLogon` 由 unattend 首登自动注册并运行，**未做任何手工修复/重注册**：`state.json status=Completed`、`completedSteps=66/66`、`error=null`、`completedAtUtc=2026-12-30T10:55:50Z`；`postlogon.log` 末行 `all steps completed; scheduling reboot`；`first-logon.log` 168 行并以 `all done` 结束；优化完成后系统自动重启（重启前捕获“更新正在进行中。请不要关机”，截图 `02-post-optimization-reboot-updating.png`）。
- 部署后软件确认框：重启后 App 自动打开「软件安装」页并弹出「部署后软件安装」确认框，列出 `[将安装] Node.js（LTS）`，提供“确认并开始安装 / 暂不安装”两个按钮；截图 `03-postdeploy-dialog-nodejs.png`。
- 实际点击“暂不安装”：在客户机以 Administrator 交互会话运行 UIA 脚本（临时计划任务 `DopsUiRun`），结果 `action=invoke target=暂不安装 // invoked`；3 秒后 UI 树无确认框，回到软件安装页（保留原选择显示“已选 1 项 / 共 76 项”，未开始安装）；截图 `04-after-skip-software-page.png`、UI 树 `05-uia-after-skip.txt`。应用日志仅记录 `software.postdeploy.cancelled`：`timestamp=2026-12-30T10:59:47.4912414+00:00, selectedCount=1, markerDeleted=true, error=null`；无 `confirmed`/`finished` 事件，无 msiexec/下载/安装记录。
- 终检：`C:\ProgramData\DesktopOps\post-deploy.json` 不存在（运行时标记已删）；`DesktopOpsPostDeploy`、`DesktopOpsPostLogon` 计划任务均不存在；`C:\Program Files\nodejs\node.exe` 不存在且 PATH 无 node（确认未安装任何软件）；`DesktopOps.App` 正常驻留软件页。介质源快照 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json` 仍保留在数据盘（属部署介质副本，非运行时标记；应用只读写 ProgramData 标记，该标记已删且一次性任务已删）。近 60 分钟事件日志 Critical/Error：System 11 条（Firewall 2042、SCM 7023/7030、TPM-WMI 1801 等）、Application 4 条（Security-SPP 8198、SecurityCenter 16），无任何 DesktopOps.App/Cli 或安装进程条目。
- 证据目录：`docs/testing/artifacts/20261230-full-reinstall/win11-26h2-skip-verified/`（`01`～`04` 截图、`05-uia-after-skip.txt`、`final-summary.txt`、`app-log.jsonl`、`postlogon-state.json`、`postlogon.log`、`first-logon.log`、`optimize-summary.json`、`deploy-result.json`、`hook-result.log`、`cleanup-report.json`、`probe-ready.txt`、`event-log-errors.txt`、`fixture-watcher-log.txt`）。
- 清理：测后强制关机并回滚 `pre-fullreinstall-20261230`（uid 3），VMX 临时 `nvme0:1` 行随回滚移除；当前无运行中 VM；临时数据盘文件 `C:\mihoyo\vm\win11-26h2\data12g.vmdk` 仍在磁盘（未被引用，自动清理策略拦截删除，待人工确认）。

## 4. Win10 22H2（UEFI 测试 VM，P5）

- 基线：UEFI + GPT，64GB 磁盘，C: 43.9GB、分区 1 ESP；介质位于 E: 固定分区 `E:\DesktopOpsMedia`；凭据条目 `vm10`。
- 非交互自动签名 prepare/register 成功（`DEPLOY-R-0-3-WINDOWS-43`）；PE 首次因 `--media-root E:\DesktopOpsMedia` 在 PE 下盘符变化触发 G04 预检失败，改由 MediaLocator 自动探测后通过。
- PE 完成真实部署并重启；OOBE 自动走完“重要设置/请勿关闭电脑”并进入全新桌面，仅出现网络发现浮层。证据：`evidence/win10-22h2/shots/01.png` ～ `06.png`。
- 结束后已还原快照 `P4-v2-full2-pre`。早期 App UI 完整流程未在该系统执行；后续 4.1 完成向导/PE 走查，4.2 已完成 App v2 端到端闭环。

### 4.1 Win10 22H2 App v2 UI 走查尝试（2026-12-30 18:00–18:20，部分完成，夹具环境失败）

- 基线与夹具：P5 UEFI VM `C:\home\hupo\Documents\Virtual Machines\Windows 10 x64\Windows 10 x64.vmx`（快照 `P4-v2-full2-pre`，uid 46，Windows 10 Pro for Workstations 19045.6456 / 22H2，UEFI+GPT 64GB，C: 43.9GB、E: 20GB 且存有 Win10 22H2 ISO；WinRM 凭据 `vm10` 正常）。
- 前置发现：在 App 来源步骤直接填写 ISO 文件路径时，应用完成 ISO 缓存与 SHA256 后，在版本选择步报错 `P2 不挂载 ISO。请提供 WIM/ESD 文件，ISO 支持将在后续阶段提供。`，与页面提示“选 ISO 后自动挂载、定位安装映像”矛盾（见缺陷表）。测试夹具改为在旧系统内 `Mount-DiskImage` 挂载 ISO（F:），再选 `F:\sources\install.wim`，镜像 5.82GB 获取/校验成功，索引 6 个、默认选中 Windows 10 专业版。
- 向导流程（UIA 驱动，无 CNG 弹窗）：目标磁盘探测为磁盘 0 / 分区 3 / ESP 0:1 / 确认码 `DEPLOY-R-0-3-WINDOWS-43`（提示 ESP 128MB 低于清单下限 300MB 但仍“检查通过（有警告）”）；用户名默认 `hupo` 空密码；软件清单 76 项；确认页自动识别 FirPE 环境来源 `D:\`（FirPE CD），9/9 检查通过；点击开始执行 → 最终确认 → 自动进入执行中心（15%→55% 完成载体校验、载荷注入、驱动备份与落盘/生成计划）。
- PE 阶段：未出现第二次“写入 PE 引导”确认，准备完成后自动重启进入 PE；PE 控制台显示 `pe-guided --auto --force`、`auto 模式：主确认串由计划固化，BCD 签名授权信封验签通过`（keyId=c40ac762…），格式化分区并开始 `install 映像`（3%→35%→80%）；证据截图 `docs/testing/artifacts/20261230-full-reinstall/win10-22h2-appv2-partial/01..04`。
- 失败点（夹具环境，非产品缺陷）：PE 应用镜像到 80% 时 VMware 报 `msg.vmxaiomgr.retryabort.diskfull` 并阻塞；VMware 日志显示写入快照 delta `Windows 10 x64-000001.vmdk` 时 `There is not enough space on the disk (freeSpace=0)`。根因：VM 目录位于 `C:\home` 挂载卷（junction 到 220GB 的 Userdata 卷，宿主 C: 本身尚有 90GB 空闲）；该卷在 VM 运行（vmem 8GB + 基盘 43GB + 其他 VM 约 68GB）时仅余约 32GB，PE 应用 5.8GB WIM 过程中 delta 增长到 32GB 填满卷，VMware 中止写入。宿主机层面为测试夹具容量限制，不是 DesktopOps 产品缺陷；Win10 App UI 页面走查与“无 CNG 弹窗”已观察到，但未能完成 Win10 新系统首登、部署后软件确认（含“暂不安装”分支）与截图补齐。
- 清理：强行终止被阻塞的 vmware-vmx 后移除失效运行期 vmem（8GB），回滚 P5 快照 `P4-v2-full2-pre`（uid 46）成功，Userdata 卷空闲恢复到约 40GB；`vmrun list` 无运行中 VM；临时关闭 VMware GUI 窗口。
- 向导截图补齐（18:24–18:30）：通过新交付的 `scripts/vm-full-reinstall.ps1 -Action wizard` 在新回滚的 `P4-v2-full2-pre` 上重新驱动 App 向导（`AppZip=app-fix.zip`、WIM 来源为已挂载 ISO 的 `F:\sources\install.wim`、环境来源 `D:\`、不触发开始执行），依次捕获来源、版本、安装位置、用户名设置、确认与开始 5 张截图（`win10-22h2-appv2-partial/05..09`）及确认页 UIA 树（`10-wizard-confirm-ui-tree.txt`），确认页环境来源 `D:\`、9/9 通过；随后 `-Action restore` 再次回滚快照并验证成功，`wizard`/`restore` 封装动作经实测。
- 备注：`win10-22h2`（`C:\mihoyo\vm`，`win10-22h2-verified` 快照）此前仅为尝试启动，因该快照无 WinRM 已还原，未改动。

### 4.2 Win10 22H2 App v2 端到端闭环（2026-12-30 19:10–19:43，已通过）

目的：解决 4.1 的宿主 Userdata 卷空间限制，完成 Win10 22H2 App v2 从向导到部署后软件安装的完整闭环与取证。

- 夹具（避开 Userdata 卷空间不足）：将原 P5 快照基线盘 `Windows 10 x64.vmdk`（43.15GB）+ nvram + vmx 复制到 932GB 数据卷 `C:\mihoyo\vm\win10-22h2-p5clone`（该卷剩余约 350GB），去掉克隆 VMX 中 snapshot/checkpoint 引用改为独立盘（`win10-clone.vmdk`）；原 P5 VM 与快照 `P4-v2-full2-pre`（uid 46）未改动。克隆冷启动停在登录界面，测试期间在克隆内临时设置 Administrator 自动登录（使用宿主 DPAPI 凭据，未输出密码）。旧系统准备：清理 `E:\DesktopOpsMedia` 旧缓存 5.95GB（E: 可用 13.3GB），挂载 22H2 ISO 为 F:（`F:\sources\install.wim` 6.24GB），App `app-fix.zip` 解压到 `C:\dops\app`，FirPE CD 自动识别为 `D:\`；探针夹具按 3.4 方式仅注入 `desktopops-postlogon-step-001.ps1`，并把介质快照 `selectedIds` 改为 `nodejs`（`E:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json`，19:25:04 更新；19:25:33 step-001 注入完成）。宿主仍用本地 venv pywinrm 直连新系统 DHCP IP，未改宿主 WinRM/防火墙/TrustedHosts/SMB。
- 向导（UIA 驱动）：来源 `F:\sources\install.wim` 5.82GB（复制校验完成）→ 目标 磁盘 0 / 分区 3（43GB）/ ESP 0:1 / 期望确认串 `DEPLOY-R-0-3-WINDOWS-43` → 用户名默认 `hupo` 空密码 → 软件清单 76 项 → 确认页安装环境来源自动 `D:\`，检查 9/9 通过 → 开始执行 → 10 秒倒计时后确认开始重装。
- PE 与 OOBE：`pe-guided --auto --force` 自动模式验签通过（keyId=`af9f66a8…`），磁盘 0 Windows 分区 3、ESP 1、索引 4；截图 `01-pe-auto-sign-verified-0pct.png`（应用 install 映像起始 0%）、`02-pe-apply-98pct.png`（98%），`deploy-result.json`：`mode=auto`、`succeeded=true`、`blocked=false`、`exitCode=0`、`errors=[]`（generatedAtUtc 2026-12-30T11:28:41Z）；随后自动重启，OOBE“准备就绪”（`03-oobe-ready.png`）并自动登录新系统 `DESKTOP-8CM4UBP\hupo`（IP 172.16.20.123）。
- 新系统与自动首登优化：`Microsoft Windows 10 专业版` build 19045.6456（22H2），主机名 `DESKTOP-8CM4UBP`，首登用户 `hupo`；新系统盘符为 C: Windows 43.9GB、D: 数据 20GB（旧系统 E:）、E: FirPE CD；介质快照 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json`（`selectedIds=nodejs`）。探针记录 `probe-ready 2026-12-30T19:33:05+08:00 user=hupo`；`DesktopOpsPostLogon` 自动触发、无人工修复：`state.json status=Completed`、`completedSteps=93/93`、`error=null`、`completedAtUtc=2026-12-30T11:36:51Z`；`postlogon.log` 末行 `all steps completed; scheduling reboot`；`first-logon.log` 249 行并以 `all done` 结束（19:35:58）；优化完成约 1 分钟后自动重启（WinRM 19:36:50 左右断开，19:39:30 恢复）。
- 部署后软件确认与安装：重启后自动登录 hupo，App 自动打开「软件安装」页并弹出「部署后软件安装」确认框，列出 `[将安装] Node.js（LTS）`，按钮“确认并开始安装 / 暂不安装”；截图 `04-postdeploy-dialog-nodejs.png`。在客户机以 hupo 交互会话运行 UIA 脚本实际点击“确认并开始安装”（`action=invoke target=确认并开始安装 // invoked`）：应用日志 `software.postdeploy.confirmed`（11:40:40Z，selectedCount=1），`msiexec.exe /i C:\ProgramData\DesktopOps\cache\software\nodejs\node-v26.15.1-x64.msi /qn /norestart` 成功，`software.postdeploy.finished`（11:40:49Z，`installed=1, skipped=0, failed=0, manual=0, rebootRequired=false, markerDeleted=true, error=null`，消息“部署后软件安装完成：成功 1、跳过 0、失败 0、需手动 0。”）；界面与截图 `05-postdeploy-installed.png` 一致，UI 树 `06-uia-after-confirm.txt`。
- 终检：`C:\Program Files\nodejs\node.exe` 存在（100,523,336 字节，`node --version` = `v26.15.1`，PATH 可见）；`C:\ProgramData\DesktopOps\post-deploy.json` 不存在；`DesktopOpsPostDeploy`、`DesktopOpsPostLogon` 任务均不存在；介质源快照 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json` 仍留在数据盘（属介质副本，非运行时标记）；`DesktopOps.App` 正常运行。近 60 分钟事件日志 Critical/Error：System 7 条（TPM-WMI 1796、SCM 7030/7023、WindowsUpdateClient 20 等）、Application 6 条（Security-SPP 8198、SecurityCenter 16），无任何 DesktopOps.App/Cli、node 或 msiexec 条目。
- 复现观察项：Win10 新桌面同样出现两个可见 `desktop.ini` 图标（`05-postdeploy-installed.png` 左侧）；本轮也只观察到初始最终确认倒计时，点击后准备完成自动进入 PE，无第二次 BCD 确认弹窗，与 3.2/3.3/3.4 一致。
- 证据目录：`docs/testing/artifacts/20261230-full-reinstall/win10-22h2-appv2-complete/`（`01`～`05` 截图、`06-uia-after-confirm.txt`、`final-summary.txt`、`app-log.jsonl`、`postlogon-state.json`、`postlogon.log`、`first-logon.log`、`optimize-summary.json`、`deploy-result.json`、`hook-result.log`、`cleanup-report.json`、`probe-ready.txt`、`event-log-errors.txt`）。
- 清理：测后强制停止并删除一次性克隆 VM 目录 `C:\mihoyo\vm\win10-22h2-p5clone`；原 P5 VM 快照 `P4-v2-full2-pre`（uid 46）未改动，`vmrun list` 显示无运行中 VM。

## 5. Win11 LTSC 2024

- 基线：UEFI + GPT，C: 79GB，安装 ISO 为 D:；非交互自动签名 prepare/register 成功（`DEPLOY-R-0-3-WINDOWS-79`）。
- PE 完成部署；新系统经“正在为你做准备”后自动登录 Administrator 进入桌面。证据：`evidence/win11-ltsc2024/shots/01.png` ～ `07.png`。
- 结束后已还原快照 `pre-fullreinstall-20261230`（保留 `win11-ltsc2024-verified`）。App 流程见 5.1。

### 5.1 Win11 LTSC 2024 App v2 端到端闭环（2026-12-30 19:45–20:12，已通过）

- 夹具：原 VM 快照 `pre-fullreinstall-20261230`（uid 2）位于 932GB 卷（空间充足），临时追加第二块数据盘（复用 `C:\mihoyo\vm\win11-26h2\data12g.vmdk`，旧系统 F:；清空旧 `DesktopOpsMedia` 后可用 11.94GB），测试后随快照回滚移除引用。凭据 `vmverify`（旧系统 `DPVERIFY\Administrator`，已登录会话）。旧系统推送 `C:\dops\FirPE.iso`、`app-fix.zip` 与探针夹具（仅注入 step-001，`selectedIds=nodejs`；19:55:56 更新快照），旧系统自动重启进入 PE。
- 向导（UIA 驱动）：来源 `D:\sources\install.wim`（ISO 内 4,407,696,510 字节，复制/校验完成，默认索引 1 LTSC 企业版）→ 目标 磁盘 0 / 分区 3（79GB）/ ESP 0:1 / 期望确认串 `DEPLOY-R-0-3-Windows-79` → 用户名留空 Administrator → 环境来源 ISO `C:\dops\FirPE.iso`，检查 9/9 通过 → 开始执行 → 10 秒倒计时确认。PE `pe-guided --auto --force` 自动模式验签通过（keyId=`c3116c83…`），磁盘 0 Windows 分区 3、ESP 1、索引 1；截图 `01-pe-auto-sign-verified-13pct.png`、`02-pe-progress.png`；`deploy-result.json`：`mode=auto`、`succeeded=true`、`blocked=false`、`exitCode=0`（generatedAtUtc 2026-12-30T11:58:42Z）。
- 新系统与首登优化：`Microsoft Windows 11 企业版 LTSC` build 26100.1742（24H2），主机名 `DESKTOP-PV4LG33`，首登 Administrator（IP 172.16.20.98）；卷：C: Windows 79GB、D: 数据 12GB、E: ISO、F: DESKTOPOPS CD；介质快照 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json`（`selectedIds=nodejs`）。探针记录 `probe-ready 2026-12-30T20:03:46+08:00 user=Administrator`；`DesktopOpsPostLogon` 自动触发、无人工修复：`state.json status=Completed`、66/66、`error=null`、`completedAtUtc=2026-12-30T12:06:26Z`；`first-logon.log` 168 行并以 `all done` 结束（20:05:54）；优化完成后自动重启（WinRM 断开约 166 秒后恢复）。
- 部署后软件确认与安装：重启后自动登录 Administrator，App 自动打开「软件安装」页并弹出「部署后软件安装」确认框，列出 `[将安装] Node.js（LTS）`，按钮“确认并开始安装 / 暂不安装”；截图 `03-postdeploy-dialog-nodejs.png`。以 Administrator 交互会话运行 UIA 实际点击“确认并开始安装”（`action=invoke target=确认并开始安装 // invoked`）：`software.postdeploy.confirmed`（12:10:33Z），`software.postdeploy.finished`（12:10:42Z，`installed=1, skipped=0, failed=0, manual=0, rebootRequired=false, markerDeleted=true, error=null`，消息“部署后软件安装完成：成功 1、跳过 0、失败 0、需手动 0。”）；截图 `04-postdeploy-installed.png`、UI 树 `07-uia-after-confirm.txt`。
- 终检：`C:\Program Files\nodejs\node.exe` 存在（100,523,336 字节，`v26.15.1`，PATH 可见）；`C:\ProgramData\DesktopOps\post-deploy.json` 不存在；`DesktopOpsPostDeploy`、`DesktopOpsPostLogon` 任务均不存在；介质源快照 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json` 留在数据盘（介质副本，非运行时标记）；`DesktopOps.App` 正常运行。近 60 分钟事件日志 Critical/Error：System 3 条（SCM 7023/7030/7043）、Application 5 条（Security-SPP 8198、SecurityCenter 16），无 DesktopOps/node/msiexec 条目。
- 复现观察项：桌面同样可见两个 `desktop.ini` 图标（`03-postdeploy-dialog-nodejs.png` 左侧）；本轮同样只观察到初始最终确认倒计时后自动进入 PE，无第二次 BCD 确认弹窗。
- 证据目录：`docs/testing/artifacts/20261230-full-reinstall/win11-ltsc2024-appv2-complete/`（`01`～`04` 截图、`07-uia-after-confirm.txt`、`final-summary.txt`、`app-log.jsonl`、`postlogon-state.json`、`postlogon.log`、`first-logon.log`、`optimize-summary.json`、`deploy-result.json`、`hook-result.log`、`cleanup-report.json`、`probe-ready.txt`、`event-log-errors.txt`）。
- 清理：测后强制关机并回滚 `pre-fullreinstall-20261230`（uid 2），VMX 临时 `nvme0:1` 引用随回滚移除；当前无运行中 VM。

## 6. Win10 LTSC 2019（复用 P5 UEFI 测试 VM）

- 复用 P5 UEFI+GPT VM，安装介质切换为 `U:\ISO\cn_windows_10_enterprise_ltsc_2019_x64_dvd_2efc9ac2.iso`。
- 非交互自动签名 prepare/register 成功：定制 PE WIM 约 791MB，计划确认串 `DEPLOY-R-0-3-WINDOWS-43`，自动信任锚已暂存（`AutoTrust=True`、`ManualTrust=False`）。
- PE 执行自动部署并重启；新系统 OOBE 自动走完“现在我们要进行一些重要设置 / 这可能需要几分钟”，自动进入全新桌面，仅出现可忽略的网络发现浮层。证据：`evidence/win10-ltsc2019/shots/02.png` ～ `04.png`。
- 测试中曾把 VMX CD 路径写坏导致无法引导，已修正后重测；结束后已还原快照 `P4-v2-full2-pre` 并恢复原始 `sata0:0` 为 `U:\ISO\FirPE-V2.1.1.iso`。
- 说明：该新系统同样未预置 WinRM，未能远程读取版本号/首登状态文件，判定依据为 PE 自动执行结果截图与进入 LTSC 2019 桌面截图。后续 6.1 轮已补齐 App v2 端到端在线取证。

### 6.1 Win10 LTSC 2019 App v2 端到端闭环（2026-12-30 20:15–20:42，已通过）

- 夹具：复用 P5 基线的全新一次性克隆（`C:\mihoyo\vm\win10-ltsc2019-p5clone`，来自 P5 快照基线盘 + nvram + vmx，独立盘；追加 `sata0:1` 挂载 `U:\ISO\cn_windows_10_enterprise_ltsc_2019_x64_dvd_2efc9ac2.iso`，`sata0:0` 保持 `U:\ISO\FirPE-V2.1.1.iso`；原 P5 快照 `P4-v2-full2-pre` uid46 未改动）。克隆冷启动后临时设置 Administrator 自动登录；旧系统 `vm10`（Administrator）；清理 E: 旧媒体缓存后可用 13.27GB；来源 `F:\sources\install.wim`（3,343,162,549 字节），环境来源自动 `D:\`（FirPE CD）；探针夹具仅注入 step-001（`E:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json` 20:25:35 更新；20:26:04 step-001 注入；旧系统随后自动重启进入 PE）。
- 向导：WIM 复制/校验 → 默认索引 1 LTSC 企业版 → 目标 磁盘 0 / 分区 3（43GB）/ ESP 0:1 / 期望确认串 `DEPLOY-R-0-3-WINDOWS-43` → 用户名 `hupo` → 环境来源 `D:\`，9/9 通过 → 开始执行 → 10 秒倒计时确认。PE `pe-guided --auto --force` 自动模式验签通过（keyId=`dc026d21…`），磁盘 0 Windows 分区 3、ESP 1、索引 1；截图 `01-pe-auto-sign-verified-6pct.png`；`deploy-result.json`：`mode=auto`、`succeeded=true`、`blocked=false`、`exitCode=0`（generatedAtUtc 2026-12-30T12:28:23Z）。
- 新系统与首登优化：`Microsoft Windows 10 企业版 LTSC` build 17763.1，主机名 `DESKTOP-F7E9O6D`，首登用户 `hupo`，新系统 IP 172.16.20.128；卷：C: Windows 43.9GB、D: 数据 20GB（旧 E:）、E: FirPE CD、F: LTSC ISO；OOBE“现在我们要进行一些重要设置”自动通过（截图 `02-oobe-important-settings.png`）；介质快照 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json`（`selectedIds=nodejs`）。探针记录 `probe-ready 2026-12-30T20:34:47+08:00 user=hupo`；`DesktopOpsPostLogon` 自动触发、无人工修复，随后优化任务完成：`state.json status=Completed`、`92/92`、`error=null`、`completedAtUtc=2026-12-30T12:35:27Z`；`first-logon.log` 245 行并以 `all done` 结束（20:35:19）。
- 部署后软件确认与安装：首登后 App 自动打开「软件安装」页并弹出「部署后软件安装」确认框，列出 `[将安装] Node.js（LTS）`，按钮“确认并开始安装 / 暂不安装”；截图 `03-postdeploy-dialog-nodejs.png`。该旧版 Win10 的 UIA 树只暴露主窗口与非客户区（`descendants=2`，按钮不可见），改用交互会话内 Win32 `SetCursorPos`+`mouse_event` 点击“确认并开始安装”按钮坐标（日志 `clicked h=131772 pid=5620`）：`software.postdeploy.confirmed`（12:41:05Z），`software.postdeploy.finished`（12:41:18Z，`installed=1, skipped=0, failed=0, manual=0, rebootRequired=false, markerDeleted=true, error=null`，消息“部署后软件安装完成：成功 1、跳过 0、失败 0、需手动 0。”）；截图 `04-postdeploy-installed.png`。
- 终检：`C:\Program Files\nodejs\node.exe` 存在（100,523,336 字节，`v26.15.1`，PATH 可见）；`C:\ProgramData\DesktopOps\post-deploy.json` 不存在；`DesktopOpsPostDeploy`、`DesktopOpsPostLogon` 任务均不存在；介质源快照 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json` 留在数据盘（介质副本，非运行时标记）；`DesktopOps.App` 正常运行。近 60 分钟事件日志 Critical/Error：System 16 条（SCM 7031/7023/7000、DistributedCOM 10010 等）、Application 6 条（Security-SPP 8198、SecurityCenter 16），无 DesktopOps/node/msiexec 条目。
- 复现观察项：LTSC 2019 新桌面同样可见两个 `desktop.ini` 图标（`03-postdeploy-dialog-nodejs.png`）；同样只观察到初始最终确认后直接进入 PE，无第二次 BCD 确认弹窗。
- 证据目录：`docs/testing/artifacts/20261230-full-reinstall/win10-ltsc2019-appv2-complete/`（`01`～`04` 截图、`final-summary.txt`、`app-log.jsonl`、`postlogon-state.json`、`postlogon.log`、`first-logon.log`、`optimize-summary.json`、`deploy-result.json`、`hook-result.log`、`cleanup-report.json`、`probe-ready.txt`、`event-log-errors.txt`）。
- 清理：测后强制停止并删除一次性克隆目录 `C:\mihoyo\vm\win10-ltsc2019-p5clone`；原 P5 快照 `P4-v2-full2-pre`（uid 46）未改动；`vmrun list` 无运行中 VM。

## 7. 缺陷与修复汇总

| 缺陷 | 影响 | 修复 | 验证 |
| --- | --- | --- | --- |
| CNG 签名弹窗/密码阻断自动重装 | 自动流程需人工介入 | 新增无人值守签名模式与独立自动信任锚 | 非交互 WinRM 下四套系统自动签名通过 |
| `UnattendGenerator` 缺少 `AutoLogon` | 新系统 OOBE 阻断，无法无人值守首登 | 写入 Administrator AutoLogon（LogonCount=1） | Win11 26H2 / Win10 22H2 / Win11 LTSC 2024 / Win10 LTSC 2019 均自动进桌面 |
| `FirpeInjector.OpenSourceAsync` 丢弃 ISO 盘符冒号 | App 选择 FirPE ISO 时校验报缺少 `BOOT/*` | 规范挂载根为 `F:\`，补单测 | `FirpeInjectorTests` 10/10；App v2 通过载体校验并继续部署 |
| P4B `RB-secedit` 回滚导入本地化重复主体失败 | 集成 L2 回滚失败 | `[Privilege Rights]` 主体转 SID、去重、去重 BOM，补单测 | L1/L2 14/14 通过 |
| v2 介质落位无可用非目标分区 | App v2 在仅有 C 盘的 VM 上无法落位 8.5GB 介质 | 测试夹具临时增加 12GB 数据盘 F: | App v2 完成部署；测试盘已删除 |
| 首登后桌面出现两个可见 `desktop.ini` 图标 | 新系统桌面观感异常 | 已修复：默认优化清单 `manifests/optimize/overrides/defaults.yaml` 不再默认启用 `g05-i03`（显示所有隐藏文件，设置 `Hidden=1`/`ShowSuperHidden=1`）；新增单测断言默认选择不含该条目 | Release 构建 0 错误；`OptimizationDefaultSelectionResolverTests` 通过（未追加 VM 复跑） |
| 写入 BCD 二次确认交互与文案一致性 | 界面称写入引导前会再确认，但多轮均仅观察到初始最终确认后自动进入 PE | 已修复：根因是执行中心 `DeployCenterPage` 以 `autoAdvance:true` 直接跳过“已就绪待确认”并自动重启；已移除 `autoAdvance` 与 10 秒自动重启倒计时，恢复“设置重启后自动安装 → 确认写入 BCD → 立即重启开始安装（确认）”，并同步更新 `PeDeployStrings.xaml` 中过时的 CNG/自动重启文案 | Release 构建 0 错误；全部单测通过（未追加 VM 复跑） |
| App 向导来源页可选 ISO 且提示自动挂载，但版本选择步报“P2 不挂载 ISO。请提供 WIM/ESD 文件” | 直接选择/粘贴 ISO 路径无法继续到版本列表，需手工先挂载 ISO 再填 install.wim | 已修复：缓存 ISO 在 `WimImageIndexService` 中自动只读挂载定位 `sources\install.wim`/`install.esd` 后读索引并在 `finally` 卸载；新增 `IsoAwareAppxImageProbe` 支持 ISO 的预装应用探测；来源步骤对缓存 ISO 先做挂载校验并写入 `ImageOs` | `WimImageIndexServiceTests`（ISO 挂载/卸载）、`IsoAwareAppxImageProbeTests` 新增通过；Release 构建 0 错误（未追加 VM 复跑） |
| 夹具探针前置注入破坏 `desktopops-postlogon.ps1` 的 `param` 首行 | 探针轮协调脚本解析失败，首登优化未启动、等待窗口卡住 | 仅夹具问题：3.3 轮删除注入行并手动重注册后 66/66 步完成；3.4 轮改为仅注入 `desktopops-postlogon-step-001.ps1`，不再改动协调脚本 | 探针轮首登状态与安装自删已验证；3.4 轮自动触发 66/66 通过（无人工修复） |
| “暂不安装”后介质源快照仍留在数据盘 `D:\DesktopOpsMedia\DesktopOpsPostDeploy\post-deploy.json` | 数据盘保留一份非敏感快照副本；运行时 ProgramData 标记已删且一次性任务已删，未观察到重复弹窗 | 按当前设计保留（介质源副本，非运行时标记；应用只读写 ProgramData 标记并已删除） | 3.4 轮核对（`win11-26h2-skip-verified/final-summary.txt`） |
| Win10 App v2 PE 应用镜像 80% 失败 | 夹具环境问题：宿主 Userdata 卷（`C:\home` junction，220GB）被 VM 运行内存与快照 delta 填满，VMware 报 diskfull | 改用 932GB 数据卷上的 P5 基线一次性克隆 VM（独立盘、无快照 delta 放大，测后删除），原 P5 快照未改 | 4.2 轮完整通过：PE 98%→OOBE→首登优化 93/93→Node.js 安装→自删与终检（证据 `win10-22h2-appv2-complete/`） |

## 8. 未执行 / 未验证项

| 项目 | 状态 |
| --- | --- |
| App v2 Win11 26H2 首登后状态文件、优化/AppX 清理/首登日志 | 已在 3.3 轮核对：`postlogon\state.json` Completed（66/66）、无错误；并在 3.4 轮以仅注入 step-001 的探针夹具复跑，自动触发 `DesktopOpsPostLogon`（无人工修复）后仍为 Completed 66/66、`first-logon.log` 168 行 `all done`、`postlogon.log` 末行 scheduling reboot |
| App v2 部署后软件安装页确认、实际安装小体积运行库、`DesktopOpsPostDeploy`/`post-deploy.json` 自删 | 已实际点击“确认并开始安装”：Node.js v26.15.1 安装成功（`C:\Program Files\nodejs\node.exe`，msiexec 退出码 0），界面显示成功 1/跳过 0/失败 0/需手动 0；`post-deploy.json` 与 `DesktopOpsPostDeploy`/`DesktopOpsPostLogon` 任务均已删除；证据见 `win11-26h2-probe-verified/` |
| 部署后软件“暂不安装”分支 | 已在 3.4 轮实测：点击“暂不安装” → `software.postdeploy.cancelled(selectedCount=1, markerDeleted=true)`、无 confirmed/finished → `C:\ProgramData\DesktopOps\post-deploy.json` 与任务已删、Node.js 未安装、软件页保留且无重复弹窗；证据见 `win11-26h2-skip-verified/` |
| Win10 22H2 App UI 部署向导走查与截图 | 已完成 App v2 端到端（4.2）：向导 5 页走通 → PE `--auto` 验签部署（0%→98%）→ OOBE → 新系统首登自动优化 93/93 → 自动弹部署后确认框 → 实际点击“确认并开始安装”安装 Node.js v26.15.1 → `markerDeleted=true`、任务/运行时标记自删、`state.json` Completed、事件日志无产品相关错误；证据 `win10-22h2-appv2-complete/`。先前 4.1 的 PE 80% 失败已定位为宿主 Userdata 卷空间问题并通过一次性克隆解决 |
| Win11 LTSC 2024 App v2 端到端取证明细 | 已完成（5.1）：向导 → PE `--auto` 验签（keyId=`c3116c83…`，apply 13%→完成）→ OOBE → 新系统自动首登 Administrator → 首登优化 66/66 + 自动重启 → 部署后确认框 → 实际点击“确认并开始安装”安装 Node.js v26.15.1 → `markerDeleted=true`、`post-deploy.json` 与任务自删 → `state.json` Completed、事件日志无产品相关错误；证据 `win11-ltsc2024-appv2-complete/`。此轮前报告仅有核心 CLI 重装截图，本项已补齐 |
| 新系统事件日志 Critical/Error 检查、离线挂载深检 | 四套系统新系统均已做在线事件日志检查：Win11 26H2 3.3 轮 System 15 / App 5、3.4 轮 System 11 / App 4；Win10 22H2 4.2 轮 System 7 / App 6；Win11 LTSC 2024 5.1 轮 System 3 / App 5；Win10 LTSC 2019 6.1 轮 System 16 / App 6，均为系统后台噪声，无 DesktopOps/node/msiexec 相关条目；离线挂载深检未执行（复用 VM 均通过 vmcli Snapshot Revert 或删除克隆恢复/清理） |
| Win10 LTSC 2019 App v2 端到端取证明细 | 已完成（6.1）：一次性克隆上向导 → PE `--auto` 验签（apply 6%→完成）→ OOBE → 新系统自动首登 `DESKTOP-F7E9O6D\hupo` → 首登优化 92/92 → 自动弹出部署后确认框 → Win32 鼠标点击“确认并开始安装”安装 Node.js v26.15.1 → `markerDeleted=true`、运行时标记与任务自删 → `state.json` Completed、事件日志无产品相关错误；证据 `win10-ltsc2019-appv2-complete/`；克隆已删除、原 P5 快照未动 |
| `scripts/vm-full-reinstall.ps1` 一键夹具脚本 | 已新增：`scripts/vm-full-reinstall.ps1` + `scripts/vm-full-reinstall/` 下 5 个 guest ASCII 脚本（preflight / launch-app / run-uia / uia / collect），支持 `-Action preflight|wizard|collect|restore|all`、DPAPI 凭据、vmcli 截图与快照回滚；`preflight`、`restore`、`wizard` 已在 P5 Win10 22H2 上实测通过（`artifacts/vm-full-reinstall-preflight-test/`、`artifacts/vm-full-reinstall-win10-wizard/`），`collect` 复用已验证逻辑但尚未用新封装端到端复跑（语法/ASCII 校验通过） |

## 9. 清理状态

- Win11 26H2：3.3 探针轮与 3.4 “暂不安装”轮结束后均已强制关机并回滚到干净快照 `pre-fullreinstall-20261230`（uid 3；保留 `win11-26h2-verified` uid 1），VMX 不再引用临时数据盘（`nvme0:1` 行已随回滚移除），临时打开的 VMware Workstation GUI 已关闭，当前无运行中 VM；临时数据盘文件 `C:\mihoyo\vm\win11-26h2\data12g.vmdk` 仍留在磁盘上（未被 VMX 引用，自动清理策略拦截删除，待人工确认删除）。
- Win11 LTSC 2024：5.1 轮结束后已强制关机并回滚 `pre-fullreinstall-20261230`（uid 2，临时 `nvme0:1` 引用随回滚移除，保留 `win11-ltsc2024-verified`）；当前无运行中 VM。
- P5 Win10 UEFI 测试 VM：原文件夹与快照 `P4-v2-full2-pre`（uid 46）未改动；4.1 后曾回滚并清理失效 vmem，Userdata 卷空闲约 40GB；4.2 与 6.1 在 932GB 数据卷创建的一次性克隆 `C:\mihoyo\vm\win10-22h2-p5clone`、`C:\mihoyo\vm\win10-ltsc2019-p5clone` 均已强制停止并删除；当前无运行中 VM。
- Win10 22H2 基线 VM（`C:\mihoyo\vm\win10-22h2`）：为尝试 App UI 走查短暂无头启动，未能建立远程通道；已强制关机并还原 `win10-22h2-verified`（uid 1），未修改快照。
- 未改动宿主 WinRM/防火墙/SMB/TrustedHosts；未在文档或证据中写入密码、令牌或 DPAPI 明文。
- 本轮未处理工作区中与测试无关的 `LICENSE`、`README.md` 已有改动。

## 10. 结论

- 通过：自动签名改造；Release 构建；受影响单测；集成 L1/L2 14/14；四套系统核心重装闭环（Win11 26H2、Win10 22H2、Win11 LTSC 2024、Win10 LTSC 2019）。
- 通过（Win11 26H2 App v2 探针取证轮）：向导 → 执行中心 → PE 自动部署 → 自动首登桌面 → 首登清理/优化 66/66 步（`state.json` Completed、无错误）与自动重启 → 自动打开软件安装页并弹出部署后确认框 → 实际点击“确认并开始安装”成功安装 Node.js v26.15.1 → `post-deploy.json` 与 `DesktopOpsPostDeploy` 任务自删 → 首登日志/优化日志/事件日志核对无 DesktopOps 相关 Critical/Error。证据见 `docs/testing/artifacts/20261230-full-reinstall/win11-26h2-probe-verified/`。
- 通过（Win11 26H2 App v2 “暂不安装”分支，2026-12-30 18:35–19:03）：自动首登（仅注入 step-001 的探针夹具，无人工修复）优化 66/66 完成并自动重启 → 自动弹出部署后确认框 → 实际点击“暂不安装” → 仅记录 `software.postdeploy.cancelled(selectedCount=1, markerDeleted=true)`，`C:\ProgramData\DesktopOps\post-deploy.json` 与任务删除，Node.js 未安装，无 confirmed/finished/msiexec，事件日志无 DesktopOps 相关 Critical/Error。证据见 `docs/testing/artifacts/20261230-full-reinstall/win11-26h2-skip-verified/`。
- 通过（Win10 22H2 App v2 端到端，2026-12-30 19:10–19:43）：一次性克隆 VM 上完成向导 → 执行中心 → PE 自动验签（apply 0%→98%）→ OOBE → 新系统自动首登 `DESKTOP-8CM4UBP\hupo` → 首登优化 93/93 自动完成并重启 → 自动弹出部署后确认框 → 实际点击“确认并开始安装”成功安装 Node.js v26.15.1 → `software.postdeploy.finished(installed=1, failed=0, markerDeleted=true)` → 运行时标记 `post-deploy.json` 与 `DesktopOpsPostDeploy`/`DesktopOpsPostLogon` 任务自删 → 首登/优化/事件日志核对无产品相关 Critical/Error。证据见 `docs/testing/artifacts/20261230-full-reinstall/win10-22h2-appv2-complete/`；一次性克隆已删除，原 P5 快照未动。
- 通过（Win11 LTSC 2024 App v2 端到端，2026-12-30 19:45–20:12）：向导 → 执行中心 → PE 自动验签（apply 13%→完成）→ OOBE → 新系统自动首登 `DESKTOP-PV4LG33\Administrator` → 首登优化 66/66 自动完成并重启 → 自动弹出部署后确认框 → 实际点击“确认并开始安装”成功安装 Node.js v26.15.1 → `software.postdeploy.finished(installed=1, failed=0, markerDeleted=true)` → 运行时标记与任务自删 → 首登/优化/事件日志核对无产品相关错误。证据见 `docs/testing/artifacts/20261230-full-reinstall/win11-ltsc2024-appv2-complete/`；快照已回滚。
- 通过（Win10 LTSC 2019 App v2 端到端，2026-12-30 20:15–20:42）：一次性克隆 VM 上完成向导 → 执行中心 → PE 自动验签（apply 6%→完成）→ OOBE → 新系统自动首登 `DESKTOP-F7E9O6D\hupo` → 首登优化 92/92 自动完成 → 自动弹出部署后确认框 → Win32 鼠标点击“确认并开始安装”成功安装 Node.js v26.15.1 → `software.postdeploy.finished(installed=1, failed=0, markerDeleted=true)` → 运行时标记与任务自删 → 首登/优化/事件日志核对无产品相关错误。证据见 `docs/testing/artifacts/20261230-full-reinstall/win10-ltsc2019-appv2-complete/`；克隆已删除，原 P5 快照未动。
- 未执行/部分执行：离线挂载深检未做；`scripts/vm-full-reinstall.ps1` 已交付，`preflight`/`restore`/`wizard` 已实测，`collect` 复用已验证逻辑但未用新封装端到端复跑。四套系统在线端到端与终检核对均已通过。
- 结论：四套系统（Win11 26H2、Win10 22H2、Win11 LTSC 2024、Win10 LTSC 2019）的自动签名重装、首登优化、部署后软件环节（含安装与跳过分支）、任务/标记自删与在线事件日志核对全部通过；保留产品侧待复核观察项：可见 `desktop.ini` 图标（四轮均复现）、BCD 二次确认文案一致性、ISO 来源无法直达版本选择（`P2 不挂载 ISO`）以及“暂不安装”后介质源快照仍留在数据盘（运行时标记已删）；离线挂载深检与夹具脚本 `collect` 端到端复跑未执行。

## 11. 测试后修复跟进（2026-12-30）

根据本报告缺陷表直接修复产品问题并完善开发文档，**未追加任何 VM/加测运行**，仅执行本地构建与单元测试：

| 问题 | 修复内容 | 本地验证 |
| --- | --- | --- |
| 可见 `desktop.ini` 图标 | `manifests/optimize/overrides/defaults.yaml` 移除默认勾选的 `g05-i03`（显示所有隐藏文件）；保留该条目供用户手动勾选 | `OptimizationDefaultSelectionResolverTests` 新增默认不启用断言，目标测试 34/34、全部单测通过 |
| BCD 二次确认与自动重启不一致 | 执行中心/PE 部署 VM 去掉 `autoAdvance` 与自动重启倒计时，恢复四态流程：开始重装 → 准备完成（已就绪）→ 点“设置重启后自动安装”弹确认框写入 BCD → 点“立即重启开始安装”弹确认框重启；同步更新 `PeDeploy.ModeAutoHint`（自动签名无 CNG 弹窗）、`PeDeploy.Boundary`、`PeDeploy.PlanTokens`、`PeDeploy.ConfirmRegisterRollback` | Release 构建 0 警告 0 错误；全部单测通过 |
| ISO 来源无法直达版本选择 | `WimImageIndexService` 对 `.iso` 只读挂载定位 install.wim/esd → DISM 读索引 → `finally` 卸载；新增 `IsoAwareAppxImageProbe` 装饰器让预装应用探测支持 ISO；`ImageSourceStepViewModel` 对缓存 ISO 做挂载校验并读取 `ImageOs`/兼容性警告；`ImageSelectionStepViewModel` 展示 ISO 挂载/探测错误 | `WimImageIndexServiceTests`、`IsoAwareAppxImageProbeTests`、`IsoMediaMounterTests` 等 34/34 通过；全部单测通过 |
| 文档同步 | 更新 README、quickstart、cli-reference、security、architecture、support-matrix、failure-recovery、pe-firpe、contributing、testing/README：自动/人工双签名模式、ISO 挂载支持、BCD 二次确认流程、测试报告与 `scripts/vm-full-reinstall.ps1` 说明 | 文档人工核对 |

本地构建/测试结果：`dotnet build DesktopOps.sln -c Release` 0 警告 0 错误；单元测试 Core 734、Infrastructure 1440、Cli 15、App 8 全部通过；Integration 集成测试 17 项按设计跳过（需要显式设置 `DESKTOPOPS_RUN_VM_TESTS=1` 与一次性 VM，本轮未运行）。
