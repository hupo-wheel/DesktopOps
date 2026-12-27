# DesktopOps VM 验证报告（dev @ 4172702）

- 验证日期：2026-12-27
- 产品版本：`0.2.0-p2`（自包含发布：`artifacts/vm-verify-4172702/publish/DesktopOps.App`）
- 验证主机：YuehaiClient02（12 vCPU / 32GB / VMware Workstation 26.0）
- 虚拟机位置：`C:\mihoyo\vm\<OsId>\`（4 台均处于关机态，各有 `verified` 快照）
- 证据位置：`artifacts/vm-verify-4172702\`（脚本 `scripts\`、产品生成物 `gen-*\`、逐系统证据 `win10-22h2\` `win10-ltsc2019\` `win11-26h2\` `win11-ltsc2024\` 与共享 `evidence\`）
- 集成测试产物：`docs/testing/artifacts/20261227-202642`（L1）、`docs/testing/artifacts/20261227-202835`（L2）

## 1. 总体结论

4 套系统全部通过；`Integration.Tests` L1 + L2 在 Win10 22H2 VM 上全通过。共发现并处理 2 个产品回归（已本地修复，未提交）与 1 个镜像文件损坏（非产品问题，已改用用户新下载的 12 月 consumer ISO 验证通过）。

| 系统 | 镜像 / 索引 | 固件 | Build | 优化步数 | 优化耗时 | 首登→软件安装页 | 自检 | 取消勾选回滚 | 快照 | 结果 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Win10 22H2 专业版 | U:\ISO consumer 22H2 Oct2025 / Pro | BIOS | 19045 | 141（全勾选） | 20:18:51→20:23:29（4m38s） | 20:23:29 完成 → 20:24:21 重启 → 20:24:49 App 软件页 | 9/9 | 通过（108 步过滤，箭头/压缩角标恢复） | win10-22h2-verified | 通过 |
| Win10 LTSC 2019 | U:\ISO LTSC 2019 / EnterpriseS | BIOS | 17763 | 109 | 21:05:37→21:06:22（45s） | 21:06:22 完成 → 21:06:41 重启 → 21:07:10 App 软件页 | 9/9 | 同生成物含过滤逻辑，未单独重装 | win10-ltsc2019-verified | 通过 |
| Win11 LTSC 2024 | U:\ISO LTSC 2024 / EnterpriseS | UEFI+SB | 26100 | 58 | 22:12:40→22:15:01（2m21s） | 22:15:01 完成 → 22:15:42 重启 → 22:16:09 App 软件页 | 9/9 | 通过（箭头/压缩角标恢复） | win11-ltsc2024-verified | 通过 |
| Win11 26H2 专业版 | Downloads Dec2026 consumer / Pro(索引4) | UEFI+SB | 26300.10251 | 58 | 22:44:37→22:47:08（2m31s） | 22:47:08 完成 → 22:47:48 重启 → 22:48:16 App 软件页 | 9/9 | 通过（箭头/压缩角标恢复） | win11-26h2-verified | 通过 |

> 26H2 镜像说明：计划里的 `C:\mihoyo\zh-cn_windows_11_business_editions_version_26h2_updated_nov_2026_x64_dvd_946c126d.iso`（11 月 business）在安装阶段 Apply Image 时报 `0x80070570`（`wmploc.DLL.mun` 损坏），**无法应用镜像**；按用户提示改用 `C:\home\hupo\Downloads\zh-cn_windows_11_consumer_editions_version_26h2_updated_dec_2026_x64_dvd_9a9c5aa2.iso`（12 月 consumer，Pro 索引 4）后安装与全部验证通过。

## 2. 逐项清单对应

### 2.1 OOBE / 首登

| 项 | Win10 22H2 | LTSC 2019 | Win11 LTSC 2024 | Win11 26H2 |
| --- | --- | --- | --- | --- |
| 本地账户免联网、无需手点 BypassNRO | 通过 | 通过（1809 不支持 BypassNRO 时由本地账户+HideWireless 保障无阻塞） | 通过 | 通过 |
| 实际落盘 `HKLM\...\OOBE\BypassNRO=1` | 1 | 1 | 1 | 1 |
| unattend `HideWirelessSetupInOOBE=true` | 是 | 是 | 是 | 是 |
| `FirstLogonCommands` 仅 `desktopops-postlogon.ps1 -Register` | 通过 | 通过 | 通过 | 通过 |
| `DesktopOpsPostLogon` 在 Explorer 就绪后运行、完成后自删 | 通过（NO_REBOOT 首登、重启后任务 NOT_FOUND） | 通过 | 通过 | 通过 |
| `postlogon/state.json` 状态 Completed、步数一致、无重复执行 | 141/141 exit=0 | 109/109 exit=0 | 58/58 exit=0 | 58/58 exit=0 |
| `first-logon.log` 正常（分块 apply、不杀 explorer 通知 Shell） | 通过 | 通过 | 通过 | 通过 |

证据：`win10-22h2/evidence.json`、`win10-ltsc2019/verify.json`、`win11-ltsc2024/verify.json`、`win11-26h2/verify.json`（含 `state`、`unattend`、`tasks`、`logs.postlogonTail`、`logs.appKeyEvents`）。各系统完整时间线见 `*/timeline/*.jsonl` 与 `evidence/win10-timeline/manual.jsonl`。

### 2.2 等待窗口、自动重启与软件安装页

- 优化运行期间产品处于等待门控（`EvaluatePostLogonGate` WaitForOptimization），不弹软件安装页；`Completed` 后自动重启（`all steps completed; scheduling reboot`），重启后直接进入软件安装页并弹出“部署后软件安装”。
- **Win11 26H2**：`win11-26h2/waitwindow.png`（shot-155）清晰捕获独立等待窗口“DesktopOps 系统优化进行中”（部分被自动弹出的 Start 菜单遮挡左边）；重启后 `win11-26h2/software-page.png` 为软件安装页。
- **Win11 LTSC 2024**：`win11-ltsc2024/waitwindow-shot1.png` / `shot2.png` 可见白色等待窗口（部分被 Start 菜单遮挡）；`software-page.png` 为软件安装页。
- **Win10 22H2**：优化在 Windows OOBE 收尾阶段完成并自动重启；`evidence/win10-waitwindow-check.png` 实为 Windows 自身“马上就好”OOBE 画面，**不是**产品等待窗口（原始 Watch 截屏未成功），产品等待窗口未获独立截图；等待门控逻辑与重启时序由 `state.json`、`postlogon.log`、重启后 App 行为与集成测试的等待窗口断言覆盖。
- **Win10 LTSC 2019**：优化仅 45s 即完成，被 OOBE 收尾蓝屏（`win10-ltsc2019/oobe-finishing.png`“这可能需要几分钟”）遮挡，未能截到产品等待窗口；时序符合“优化快于 OOBE 结束时窗口不显现”。
- `DesktopOpsPostDeploy`：重启后由 App 触发 `--route software --post-deploy` 并自删（各系统 `tasks.DesktopOpsPostDeploy.present=false`），无重复重启循环。

### 2.3 图标修复与自愈

| 项 | Win10 22H2 | LTSC 2019 | Win11 LTSC 2024 | Win11 26H2 |
| --- | --- | --- | --- | --- |
| `C:\Windows\Blank.ico` 存在、15086 字节、有效 ICO（16/32/48） | 通过 | 通过 | 通过 | 通过 |
| `Shell Icons` 29/77/179 → `%SystemRoot%\Blank.ico`（REG_EXPAND_SZ） | 通过 | 通过 | 通过 | 通过 |
| 桌面快捷方式/UAC 图标无白块（截图） | `evidence/win10-after-selfheal.png` | `after-selfheal.png` | `after-selfheal.png` | `after-selfheal.png` |
| 自愈：删除/损坏 Blank.ico 后启动 App 自动补写并通知 Shell | 两轮通过 | 两轮通过 | 两轮通过 | 两轮通过 |
| 自愈不改/删注册表其他外观设置 | 通过 | 通过 | 通过 | 通过 |
| 取消勾选 g05-i04/05/06 后不写 ico/注册表、回滚后默认箭头与压缩角标恢复 | 通过（108 步，`win10-unchecked-restored.png`） | 生成物过滤逻辑同源（109 步），未单独重装回测 | 通过（`unchecked-restored.png`） | 通过（`unchecked-restored.png`） |

自愈证据：各系统 `selfheal.json`（`app.shell_icons.repair` `neededRepair=true` / `iconWritten=true`）；回滚证据：`uncheck-restore.json`。

### 2.4 计划任务

- `DesktopOpsPostDeploy`：PT20S 登录触发、IgnoreNew、HighestAvailable、`--route software --post-deploy`，由 `UnattendGenerator.BuildPostDeployTaskXml` / `PostDeployConstants` 生成并在 4 套系统上按预期执行与自删。
- `DesktopOpsFirstLogon`：`FirstLogonScriptBuilder` 定义 `TaskName=DesktopOpsFirstLogon`、`LogonDelay=PT2M`、SYSTEM（S-1-5-18）、IgnoreNew，**仅**在部署/`UnattendGenerator` 流程使用；本次 ReviewExport + PostLogon 导出流程不生成该任务（4 套系统均 `NOT_FOUND`，属预期流程差异，非缺陷）。
- 首次登录耗时：优化在首登后立即启动并自动重启（各系统 45s–4m38s），未见重复登录/重复执行。

### 2.5 集成测试（Win10 22H2 VM，`172.16.20.10`，DPAPI 凭据 `vmverify`）

- L1：`9/9` 通过，约 1m46s，`docs/testing/artifacts/20261227-202642`。
- L2：`5/5` 通过，约 3m8s，`docs/testing/artifacts/20261227-202835`。
- L3：按约定 Skip。
- 原有 `vm/vm10/vm2.bin` 未改动；临时明文密码文件 `artifacts/vm-verify-4172702/vm-password.txt` 已删除。

## 3. 问题、根因、修正与复测

| # | 现象 | 根因 | 修正 | 复测 |
| --- | --- | --- | --- | --- |
| 1 | 单测 `g09-i10` 失败：优化脚本分块超 30000 字符 | 远端 dev 将 Shell 通知代码内联进每块 `FinalFooter` | 产品修复：`OptimizeScriptBuilder.cs` 新增 `Invoke-OptShellNotify` 写入 optlib，`FinalFooter` 改为调用该函数 | Core 719/719、Infra 1270/1270 通过；4 套 VM 优化脚本全部应用成功 |
| 2 | 构建警告 CA1822 | `ShellIconOverlayRepairService.Repair()` 未用实例成员 | 产品修复：改为 `public static ShellIconRepairResult Repair()` | 构建 0 错误 0 警告；4 套 VM 自愈通过 |
| 3 | Win11 UEFI “No Media / Time out” | Windows UEFI CD 引导需在 “Press any key to boot from CD or DVD” 按任意键；`vmcli sendKeyEvent` 无效；26H2 新 ISO 提示延迟约 17s | 夹具：用 `vmcli MKS sendKeySequence " "` 在窗口期发送按键（约 12–25s） | 26H2 / LTSC 2024 均正常进入安装 |
| 4 | Win11 要求 TPM 2.0 / SecureBoot | VMware Workstation 未加密 VM 无法添加 vTPM（`managedVM.autoAddVTPM` 不生效） | 夹具：Autounattend `windowsPE` RunSynchronous 写 `HKLM\SYSTEM\Setup\LabConfig` 的 `BypassTPMCheck`、`BypassSecureBootCheck`（仅测试夹具，不改产品）；真实 vTPM 路径未在本次环境验证 | 两套 Win11 安装与验证通过 |
| 5 | Win11 初始安装 EFI 分区与 NTFS 同时分配 C 盘符 | 夹具 `ModifyPartitions` 给 FAT32 EFI 也写了 Letter C | 夹具：仅 NTFS 分区分配 Letter C | 已随 #7 一并验证 |
| 6 | LTSC 2019 首次安装后 `172.16.20.10` 不可达（DHCP） | specialize 阶段网卡未就绪，netconfig 等待超时 | 夹具：注册 `DopsNetConfig` ONSTART SYSTEM 任务、等待 180s（首登 `-Quick` 20s）、日志 `C:\Windows\Temp\dops-netconfig.log`、放行 WinRM/ICMPv4；重建 answer ISO 并重建该 VM | LTSC 2019 WinRM/ICMP/静态 IP 正常，集成测试前置连通 |
| 7 | Win11 26H2 安装 40% “安装失败” | 原 `C:\mihoyo` 11 月 business ISO 损坏：`tbt_err_F.log` 显示 `wmploc.DLL.mun` GLE 1392、`Failure while applying image 2 for D:\Sources\Install.wim. Error 0x80070570` | 改用用户新下载的 `C:\home\hupo\Downloads\zh-cn_windows_11_consumer_editions_version_26h2_updated_dec_2026_x64_dvd_9a9c5aa2.iso`（Pro 索引 4） | 安装成功，26H2 全链路通过；诊断日志保留于 `win11-26h2/diag-logs/` |
| 8 | 等待窗口截图不完整 | Win10 优化与 Windows OOBE 收尾重叠或被 Start 菜单遮挡；Win11 启动自动弹出 Start 菜单遮挡窗口左侧 | 不修改产品；保留现有截图并如实标注，等待门控逻辑由代码/单测/集成测试覆盖 | Win11 26H2 已获清晰等待窗口截图 |
| 9 | `vmrun stop soft` 挂起 | 未装 VMware Tools | 改用 Guest 内 `shutdown /s /t 0 /f` 或 `vmrun stop hard` | 全部 VM 正常关机并建快照 |

## 4. 夹具与产品边界说明

- 夹具脚本均在 `artifacts/vm-verify-4172702/scripts/`（`Build-AnswerMedia.ps1`、`New-TestVm.ps1`、`ConfigGen/`、`Guest-*.ps1`、`watch-os.sh`、`Read-WimEditions.ps1` 等），**未修改产品代码**（产品仅有 #1、#2 两处修复）。
- 产品 `UnattendBuilder` 仅生成 `windowsPE(International-Core)` + `specialize` + `oobeSystem`，夹具自建 `Autounattend.xml` 补全 `windowsPE/Microsoft-Windows-Setup`、分区与 `specialize` 载荷复制/任务注册；`ConfigGen` 直接引用 Core/Infrastructure 调用 `PostLogonScriptBuilder.Build`、`UnattendBuilder.BuildWithScripts`、`OptimizeScriptBuilder.BuildFirstLogonCommands`、`OptimizeConsistencyAudit.FilterSelection`、`UnattendGenerator.BuildPostDeployTaskXml` 生成产品生成物（`gen-win10` 141 步、`gen-win10-unchecked` 108 步、`gen-win10-ltsc2019` 109 步、`gen-win11-26h2` 58 步、`gen-win11-ltsc2024` 58 步）。
- 优化勾选与过滤在 4 套系统按 `ImageOs` 实际生效：xiaoyuer 在 >=26100 隐藏、Win11 隐藏 IE 项等；108 步取消勾选集合验证了无 ico/注册表写入。
- 软件安装清单使用最小/空集以缩短验证时长；软件安装页行为（页面呈现、部署后弹窗、`--post-deploy` 任务自删）已验证，未逐个安装真实软件包。

## 5. 耗时与成本校准

| 阶段 | 预计 | 实际 |
| --- | --- | --- |
| 1 构建/发布/准备 | 10 分钟 | 约 15 分钟（含 2 处修复与单测） |
| 2 夹具脚本与生成物 | 40–60 分钟 | 约 40 分钟（含 IMAPI2FS、specialize 载荷、EFI 引导排查） |
| 3 Win10 22H2 + 集成测试 | 60–90 分钟 | 约 55 分钟（安装约 12 分钟；L1+L2 约 5 分钟） |
| 4 Win10 LTSC 2019 | 60–90 分钟 | 约 45 分钟（含网络夹具重建 VM） |
| 5 Win11 26H2 | 60–90 分钟 | 约 75 分钟（含 11 月 ISO 损坏诊断与换镜像重装） |
| 6 Win11 LTSC 2024 | 60–90 分钟 | 约 40 分钟 |
| 7 证据整理与报告 | 15 分钟 | 约 15 分钟 |
| 合计 | 4.5–7 小时 | 约 4 小时 45 分（墙钟；大部分为挂机安装/等待） |

成本：按计划口径使用 DS Flash 400K 上下文，官方刊例价估算闲时约 ¥3–8、高峰约 ¥6–16、建议预留 ¥10–30；本次实际墙钟落在预估内（含一次换 ISO 重装），未产生额外付费资源。

## 6. 工作区状态与遗留建议

- 保留的预期改动（未提交，待确认后提交）：`src/DesktopOps.Infrastructure/Optimization/OptimizeScriptBuilder.cs`、`src/DesktopOps.App/Services/ShellIconOverlayRepairService.cs`。
- 已回退 build/publish 产生的非预期 `packages.lock.json` 改动；`.qoder-credits/` 为既有未跟踪目录。
- 4 台测试 VM 均保留在 `C:\mihoyo\vm\` 且各有 verified 关机快照，可随时复跑；C 盘剩余约 93GB。
- 建议后续（非本次阻塞）：在真实 vTPM/加密 VM 上补测 Win11 TPM 校验路径；对 Win10 22H2/LTSC 2019 用更慢优化步骤或关 OOBE 收尾补拍产品等待窗口截图；将 `DesktopOpsFirstLogon`（部署流程）纳入单独验证。
