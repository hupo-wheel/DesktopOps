# P5-C PE 内引导部署测试报告

> 历史报告说明：本报告记录 2026-12-15 当时的测试结果，其中提到的固定口令 `BCD-OVERWRITE-OK` 已在后续版本**废弃**。现行机制为 CNG 签名的 `BCDSIG-v1` 一次性授权信封（见 [security.md](../security.md) 2.2 与 [README.md](README.md) 第 11 节），旧口令在所有入口都会被拒绝并要求迁移。

- 生成时间：2026-12-15
- 目标虚拟机：172.16.20.10（VMware，4 vCPU / 4096 MB / 64 GB EFI / vmnet8 NAT；快照 `P5C-pre-full2`）
- 开发机：YUEHAICLIENT02 / hupo
- 安装介质：`CCCOMA_X64FRE_ZH-CN_DV9.iso`（Windows 10 22H2，`sources\install.wim`，本地介质模式，不依赖 SMB 共享）

## 汇总

| 层级 | 结果 | 说明 |
| --- | --- | --- |
| Release 构建 | 0 警告 0 错误 | `dotnet build DesktopOps.sln -c Release` |
| 单元测试 | 全部通过 | Core 206 / Infrastructure 602；Integration 14 通过 + 3 跳过（VM 门控） |
| 探针级 E2E | E2E-PASS | `guid={280ddc49-f3c2-11f1-9b4c-000c29059762}`：PE 内 `pe-guided` 以 Probe 模式跑完 dry-run 链并回写结果，随后注销引导项、清理暂存，BCE loader 残留检查通过 |
| 全量破坏性 E2E | E2E-FULL2-PASS | `guid={280ddc4a-f3c2-11f1-9b4c-000c29059762}`：真实 format / apply-image / bcdboot / unattend-executed，重启进入新 Windows OOBE 并首启，随后 hard stop → 还原快照 `P5C-pre-full2` → 环境校验通过 |

## 产品能力（P5-C 交付）

- **计划驱动**：主机端 `pe-guided prepare` 校验计划（`deploy-plan.json`，kind=`desktopops.pe-guided-plan`）并复制 diskpart 模板到暂存目录；PE 侧 `pe-guided` 在默认暂存根（`C:\DesktopOpsPE` 等）或显式 `--plan/--staging` 定位计划。
- **三种模式**：
  - `manual`：PE 内由用户键入四要素主确认串（`DEPLOY-R-<disk>-<part>-<discriminator>-<gb>`，最多 3 次重试）与 BCD 覆盖串（`BCD-OVERWRITE-OK`）；计划内不得固化确认串。
  - `auto`：确认串已由准备端固化在计划文件中，PE 侧仍要求命令行 `--auto` 双重确认；计划内必须与四要素匹配。
  - `probe`：仅渲染 dry-run 计划并回写结果，零变更、不重启。
- **环境守门**：非 WinPE 退出码 `NotPe`；非提权 `Guard`；结构非法/确认串不匹配/缺少 `--auto` 一律 fail-closed。
- **复用 P4 部署链**：确认通过后调用 `DeployStageExecutor`，执行结束把 `deploy-result.json`（kind=`desktopops.pe-guided-result`）回写暂存目录与 `X:\DesktopOps`。
- **重启**：仅 `auto` 且计划显式 `rebootOnSuccess=true` 自动重启；`manual` 由用户按键确认；`probe` 永不重启。
- **PE 钩子**：`manifests/pe/assets/onBootFinished.cmd` 的 payload 分支改为 `DesktopOps.Cli.exe pe-guided --auto`。

## 部署链修复（本轮根因）

| 步骤 | 变更 | 解决的问题 |
| --- | --- | --- |
| D02.share | `ShareUnc`/`ShareLetter` 为空（本地介质）时跳过 `net use`，记 Skipped | 无声环境凭据提示挂起；本地介质部署不再依赖宿主 SMB |
| D08a.copy-image | 格式化前检测镜像是否位于将被格式化的目标分区（`windowsDrive`）：是则将整个介质目录递归复制到非目标 Fixed 分区（要求剩余空间 > 镜像大小 + 1 GB），并切换 `mediaRoot` | 格式化目标分区时把 `install.wim` 一并删除；不复制到 RAM（8–16 GB 内存机器会被大镜像撑爆） |
| D09e.clear-esp-bcd | UEFI 模式在 D10 bcdboot 之前删除 ESP 上旧 `\EFI\Microsoft\Boot\BCD` 及 `.LOG/.LOG1/.LOG2`，由 bcdboot 重建仅含新系统的 BCD（DryRun 记 Planned） | 部署后 `0xc000000f`（WinRE 恢复界面）：旧 BCD 的 default/bootsequence 仍指向已格式化原系统或 PE ramdisk |
| 编排器共享挂载 | `net use <letter> <unc> /persistent:no /user:guest ""` + 30 s 超时；失败后以 `net use <letter>` 查询确认 | PE 非交互 `net use` 等待凭据输入无限挂起 |

## 用例明细

| 用例 | 级别 | 内容 | 结果 | 证据 |
| --- | --- | --- | --- | --- |
| PeGuidedPlanValidatorTests | 单测 | manual/auto/probe 计划校验、确认串固化规则、结构非法拒绝（判别串/卷标/共享成对/UEFI ESP） | Passed | `tests/DesktopOps.Infrastructure.Tests/Pe/Guided/PeGuidedTests.cs` |
| PeGuidedPlanStoreTests | 单测 | 计划读写往返、损坏 JSON 报错、显式/暂存根枚举 | Passed | 同上 |
| PeGuidedOrchestratorTests | 单测 | 非 PE 拒绝、Probe 走 dry-run 并写结果、手动 3 次不匹配阻断、手动确认串透传、auto 需 `--auto`、auto 执行并重启、先挂共享再跑链、`--force` 绕过结果标记、prepare 写计划与模板 | Passed | 同上 |
| DeployStageExecutorShareSkipTests | 单测 | 本地介质（空共享）跳过 `net use`，`IProcessRunner` 零调用 | Passed | `tests/DesktopOps.Infrastructure.Tests/Deployment/Gate3/DeployStageExecutorShareSkipTests.cs` |
| DeployStageExecutorTests | 单测 | 步骤序列含 `D09e.clear-esp-bcd`（DryRun / Real 两处） | Passed | `tests/DesktopOps.Infrastructure.Tests/Deployment/Gate3/DeployStageExecutorTests.cs` |
| P5-C Probe E2E | VM 探针 | 注册一次性 PE 引导 → PE 内 `pe-guided` Probe dry-run → 回写 `deploy-result.json`（10811 B）→ 注销引导项，BCE 中 loader/description/staging/state 全部清理 | E2E-PASS | `artifacts/vm-evidence-p5c-probe/`（含 `36-result.txt`） |
| P5-C Full E2E | VM 全量破坏性 | 重建带证据钩子的 WIM → 快照 `P5C-pre-full2` → `pe-guided prepare`（auto，固化 `DEPLOY-R-0-3-WINDOWS-63` / `BCD-OVERWRITE-OK`）→ 注册引导并重启入 PE → 向导真实执行部署链（format / apply-image / bcdboot / unattend）→ 重启进入新 Windows OOBE → 8 轮首启截图 → hard stop → 还原快照 → 环境校验 `pending=False staging=False state=False` | E2E-FULL2-PASS | `artifacts/vm-evidence-p5c-full2/`（`12-result.txt`、`40-pe-60.png` OOBE 区域设置界面、`41-firstboot-00..07.png`、`03-plan.json`、`00/11-bootmgr-*.txt`） |

## 测试范围与闸门

- 本轮实跑（已获 P5-C 授权）：仅针对专用测试虚拟机 172.16.20.10；VM 前置快照 `P5C-pre-full2`，测试结束 hard stop 并还原快照，引导项/暂存/状态校验干净。
- 破坏性步骤（diskpart clean/format、DISM Apply-Image、bcdboot、unattend）均在 PE 内由 `pe-guided` 确认串守门后执行：`manual` 需人工键入两串；`auto` 需准备端固化 + PE 命令行 `--auto` 双重确认；`probe` 永不实写。
- 宿主 SMB 改动（匿名只读 + 关闭签名强制）为排查 67 错临时措施，最终方案改为本地介质绕开；测试后以 `artifacts/rollback-host-smb.ps1` 回滚。
- 不内置/不下载任何厂商版权镜像：安装介质由用户自备 ISO，测试用 WIM 仅在本地 artifacts 下生成，不入库。

## 复现命令

```powershell
dotnet build DesktopOps.sln -c Release
dotnet test tests/DesktopOps.Core.Tests -c Release
dotnet test tests/DesktopOps.Infrastructure.Tests -c Release
dotnet test tests/DesktopOps.Integration.Tests -c Release

# 主机端准备计划（示例：auto 模式固化确认串）
DesktopOps.Cli pe-guided prepare --staging D:\DesktopOpsPE --mode auto --disk 0 --windows-partition 3 --esp-partition 1 --capacity-gb 63 --index 1 --description "P5-C full E2E evidence" --templates-root templates\diskpart

# PE 内（由 onBootFinished.cmd 钩子调用）
DesktopOps.Cli.exe pe-guided --auto
```

## 证据结构

- `artifacts/vm-evidence-p5c-probe/`：探针链证据（`31-deploy-result.json`、`32-hook-result.log`、`35-bcd-enum-after-unregister.txt`、`36-result.txt`）
- `artifacts/vm-evidence-p5c-full2/`：
  - `00-bootmgr-before.txt` / `11-bootmgr-after-revert.txt`：E2E 前后引导管理器配置（一致，恢复验证）
  - `02-prepare.txt` / `03-plan.json`：host prepare 输出与自动模式计划（含固化确认串）
  - `04-register.txt` / `06-loader-entry.txt`：一次性 PE 引导项注册与 BCE 条目
  - `12-result.txt`：`E2E-FULL2-PASS ... verify=format/apply/bcdboot/unattend-executed`
  - `40-pe-*.png`：PE 内向导与部署过程窗口截图（`40-pe-60.png` 为新系统 OOBE 区域设置界面）
  - `41-firstboot-*.png`：新系统首启截图
- `artifacts/pe-guided-full2-e2e.ps1`：全量 E2E 主脚本（8 阶段，含快照还原与环境校验）
- 测试用钩子与清单：`artifacts/e2e-p5c/manifests-full/`（测试专用，未修改产品钩子以外的产品资产）

## 过程问题与修复（自查自修记录）

| # | 现象 | 根因定位 | 修复 |
| --- | --- | --- | --- |
| 1 | PE 内 `net use Z: \\172.16.20.1\VM_Share` 报错 67（找不到网络名） | 宿主 LanmanServer 对 vmnet8 外部客户端拒绝匿名访问（NullSessionShares / restrictnullsessaccess / SMB 签名） | 经用户批准手动以管理员改宿主 SMB 匿名只读与签名；最终测试改为**本地介质模式**（`prepare` 不传 `--share-unc/--media-root`，PE 内 MediaLocator 自动探测本地介质）彻底绕开共享 |
| 2 | PE 内 `net use` 无限挂起，向导卡死在共享挂载 | 非交互环境 `net use` 等待用户名/密码输入 | `EnsureShareMountedAsync` 加 `/user:guest ""` 与 30 s 超时，失败再用 `net use <letter>` 查询确认 |
| 3 | 部署重启后 `0xc000000f` 进入 WinRE 恢复界面 | ESP 旧 BCD 的 default/bootsequence 指向已被格式化的原系统或 PE ramdisk（ramdisk 文件已随格式化丢失）；PE 本地 `bcdedit` 只操作 ramdisk，不改磁盘 ESP 的 BCD | 新增 `D09e.clear-esp-bcd`（bcdboot 前删除 ESP 旧 BCD 及日志，由 bcdboot 重建干净 BCD）；证据钩子补 `bcdedit /store S:\EFI\Microsoft\Boot\BCD /deletevalue {bootmgr} bootsequence` |
| 4 | 镜像位于目标分区时格式化后镜像被删（用户指出原理）；初版复制到 RAM 被用户否决（8–16 GB 内存机器、Win11 镜像 >8 GB 会爆内存） | 介质与目标系统分区同盘（PE 下 C: 即原系统分区，镜像在 C: 上） | 新增 `D08a.copy-image`：按 `windowsDrive` 判断镜像是否在待格式化分区，是则递归复制整个介质目录到非目标 Fixed 分区（剩余空间 > 镜像 + 1 GB） |
| 5 | D08a 初版只复制 `sources\` 导致 D11 sxs 探测失败 | 报告目录结构不完整 | `CopyDirectoryRecursive` 保持完整目录树复制 |
| 6 | 部署后首个截图全黑/看不到进度；`vmrun captureScreen` 恒 exit=-1 | `captureScreen` 在本机不可用；会话锁定时 SendInput 无效 | 改用 user32 `PrintWindow` 截取 VMware 窗口（锁屏也可用），每 20 s 密集采集 |
| 7 | 监控误报 VM stopped / WinRM 不可达 | 重启瞬间 VM 短暂不出现在 `vmrun list`；DHCP 租约过期导致 IP 由 .10 漂移到 .21 | VM 缺失需连续 3 次复查才判 stopped；在 guest 内设置静态 IP 172.16.20.10 |
| 8 | PS 5.1 解析含中文无 BOM 的监控脚本报错（MissingEndCurlyBrace / 正则报错） | Windows PowerShell 5.1 按系统代码页（GBK）读取无 BOM 脚本，中文正则与引号被误读 | 监控/钩子脚本一律纯 ASCII（或 UTF-8 BOM）；引导 GUID 正则改 `\{[0-9a-fA-F]{8}-...\}` |
| 9 | guest 内运行 CLI 报"必须安装 .NET" | 目标机无 .NET 10 运行时，framework-dependent 发布无法启动 | `dotnet publish --runtime win-x64 --self-contained true` 后经 WinRM 上传 |

经验结论：

- PE 内非交互调用 `net use` 必须带凭据参数或超时，否则会永久挂起；能绕开共享时优先本地介质探测。
- UEFI 重装必须处理 ESP 旧 BCD：bcdboot 前清掉旧 BCD，避免 default/bootsequence 指向已格式化分区导致 `0xc000000f`。
- 安装介质位于待格式化分区时，必须在格式化前把完整介质树复制到其他分区（不可放 RAM）。
- Windows PowerShell 5.1 下的自动化脚本（尤其含中文正则以纯 ASCII 为佳）；自动化截屏在会话锁定时用 `PrintWindow`，不要依赖 `SendInput`。
