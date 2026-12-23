# Win11 26H1 全量系统优化测试报告（修复后回归版）

- 日期：2026-12-23
- 测试对象：DesktopOps 系统优化全量条目（Dism++ / Windows11轻松设置移植 / 小鱼儿yr）
- 测试虚拟机：`Win11-26H1`（VMware Workstation，NAT 地址曾为 `172.16.20.69`；注意： VMware Tools 在 Guest 内实际可用，初版报告“VMware Tools 未安装”表述已更正）
- 系统版本：Windows 11 Pro 26H1，zh-CN，DISM 映像版本 `10.0.28000.2954`，Secure Boot 开启
- 实现原则：优先组策略（写入 Policies 键，不依赖 LGPO.exe）；无可用组策略时使用注册表、服务控制（SCM/`sc.exe config`）或系统命令（DISM / powercfg / net user / bcdedit 等）。

## 最终结论

在干净基线快照（`XY-26H1-Clean-Base`）上重新执行全量优化并逐项状态回读：

| 验证阶段 | 注册表目标回读 | 命令状态检查 | 执行日志 failed |
| --- | --- | --- | ---: |
| 干净基线首次全量执行（`fix6`） | **618/618 通过** | **27/27 通过** | **0** |
| 重启后回读（`postreboot6`） | **618/618 通过** | **27/27 通过** | — |
| 幂等复跑（`fix7`） | **618/618 通过** | **27/27 通过** | **0** |

补充口径说明：

- 618 个回读目标中有 **100 个属于条件不满足而跳过的条目**，校验脚本将其记为 `skipped=true`（不计入真实生效断言）；其余 **518 个实际执行的目标全部通过**。
- 组合选项逐个验证 **49/49 全部通过**（共 77 个选项目标回读全部通过，0 失败、0 命令错误）。系统优化工具各选项底层共享同一批操作实现，单项机制修通后组合项同步生效。
- `dotnet build DesktopOps.sln`：**0 警告、0 错误**；`DesktopOps.Infrastructure.Tests`：**799 通过、0 失败**。
- 相比初测（293 项中 16 项失败/未生效、5 项纯噪声、4 项部分生效，回读 621/731，命令检查 15/16），上述真实失败与噪声映射均已修复或替换为真实生效的实现；唯一不可持久化的 Defender `DisableAntiSpyware` 条目 `g03-i06` 已从清单删除，条目总数 **293 → 292**。

---

## 1. 测试范围与编译产物

| 目录 / 清单 | 条目数 | 变化 |
| --- | ---: | --- |
| `dismpp-system-optimization` | 161 | 初测 162，删除无法持久生效的 `g03-i06` |
| `win11-easy-optimize` | 27 | 数量不变，`we-6-03` 改为组策略实现 |
| `xiaoyuer-optimize` | 104 | 数量不变，重写/清理多个误映射与噪声条目 |
| **合计** | **292** | 组合项选项任务共 49 个 |

编译与回读规模：

- 首次登录执行命令：**104 条**（1 条 `optlib.ps1` 辅助库安装命令 + 103 条数据分块）；最长编码命令行 **28,458 字符**，低于 30,000 安全上限。
- 回读期望：**618 个注册表/服务目标** + **27 项命令状态检查**；`we-2-04`（DEP）在 Secure Boot 开启时由条件自动跳过，不再报假失败。
- 组合项：`bundle-combos.json` 共 **49 个**执行/校验任务。

## 2. 测试方法与判据

1. 从干净基线快照启动 VM，运行全部 104 条首登等价命令，读取 `C:\ProgramData\DesktopOps\optimize\first-logon.log`，再用独立脚本回读全部目标。
2. 正常重启 VM，重新启动测试代理后再次执行回读，验证重启持久化（含 DISM 待重启可选功能完成安装后的状态）。
3. 重启后在已优化状态上再次完整执行同一脚本，回读并统计日志 `failed`，验证幂等与可重入。
4. 组合项按“仅选中该选项”分别生成命令与期望，逐个执行并回读。
5. 对受保护键、服务启动类型、ACL 恢复、计划任务补偿结果做独立诊断核对。

### 2.1 测试环境造成的误报（已排除，非产品缺陷）

测试通过 VMware Guest Run 在服务会话中启动代理，**未发生交互式用户登录**，代理常驻 PowerShell 进程内直接回读 `HKCU` 时用户配置单元未正确映射，且该进程内 CIM 查询报错，曾造成 137 个 `HKCU key absent` / CIM 假失败。

处理：所有优化命令本来就在子 `powershell.exe` 进程中执行（HKCU 正常）；将 `run-full.ps1`、agent 的 `readback` 分支及组合校验统一改为**启动全新子 PowerShell 进程执行 `verify-readback.ps1`** 后，假失败全部消失。此问题只影响测试代理，不影响桌面端正常首登/用户会话执行。

期望校验器同时补齐：

- 条目条件（`and/or/not/os/arch/file/service/reg`）评估：条件不成立的条目目标直接标为 skipped；
- 可选 `regMove` 源键不存在时不强求目标键存在（修正 `g05-i18/i19`、`g09-i02` 误报）；
- 新增 `dismFeature`、`netUserActive`、`powerPlanActive` 检查，命令退出码结合 `okExitCodes` 判定。

## 3. 根因级修复（代码层）

### 3.1 受保护注册表键写入与 ACL 恢复

初测大量 HKCR/HKLM 失败源于 Owner=TrustedInstaller/SYSTEM、Administrators 只有只读权限。现 `OptimizeScriptBuilder`：

- 写入先直接打开；`Opt-Open` 不再对不可写已存在键返回无效可写句柄，而是交给 ACL 回退；
- `Opt-OpenW` 在直接打开失败时通过 C# `OptReg`（启用 `SeTakeOwnershipPrivilege`/`SeRestorePrivilege`）临时取得所有权并授予 `Administrators` FullControl，写入后 `finally` 中按原 SDDL 恢复；
- 已在 VM 实测 `DoSvc`、`WaaSMedicSvc`、`Search` 等键写后 Owner 恢复为 `NT AUTHORITY\SYSTEM`，原 SDDL 与初始完全一致，未残留测试账户授权。

### 3.2 `serviceStart` 不再只走注册表直写

- 首选 `sc.exe config <服务> start= auto|demand|disabled`，通过服务控制管理器修改；
- 若服务自身安全描述符拒绝（如 `DoSvc`、`WaaSMedicSvc` 返回 exit=5），回退到带 ACL 接管的 `HKLM\SYSTEM\CurrentControlSet\Services\<服务>` 注册表 `Start` 写入（禁用同时清理 `DelayedAutoStart`）；
- 写前用 `Test-OptSvc` 做幂等短路，已为目标状态时不重复调用。

实测回退写入后 `sc qc` 立即显示 `START_TYPE : 4 DISABLED`，重启后保持。

### 3.3 幂等、原始类型与“源键被重建”修复

- `regWrite` 先调 `Test-OptReg` 判断值已匹配则跳过，解决 `xy-8-17`（Office 激活保护）二次写入被拒；`Test-OptReg` 使用 `DoNotExpandEnvironmentNames` 并修正 DWORD 高位/符号与 `&`、`|` 位运算判断。
- `regDelete` 删除值与 `regMove` 删除源值改用 `Opt-OpenExisting`（`OpenSubKey` 不创建键），不再用 `CreateSubKey`。
  - 这直接消除了 `g09-i04` / `g09-i20`“源键看似被系统重建”的根因之一：旧脚本在后续删除源键值时把刚删掉的源键重新创建成空键。
- 删除键与 `Move-OptKey` 改用带 ACL 接管的 `Remove-OptKeyAcl`，删不掉明确抛错，不再静默记 `applied`。
- `regBitSet` 仅在键和值存在且长度足够时写入，失败显式抛错。

### 3.4 命令允许特定成功退出码

`OptimizeOperation` 新增可选 `OkExitCodes`（仅允许 `command` 类型、非空列表、每项 0–65535，附 Loader 校验与单测）：

- DISM 启用功能使用 `okExitCodes: [0, 3010]`，接受“成功但需重启（3010）”；
- `netsh advfirewall firewall delete rule` 使用 `okExitCodes: [0, 1]`，容忍规则原本不存在；
- `command` 默认仍要求退出码 0。

## 4. 组策略优先与纯噪声重写（清单层）

### 4.1 本轮改为组策略 / GPO 键的实现

- `g01-i01`（原“任务栏 Cortana/搜索框”）：原写 `HKCU\...\CurrentVersion\Search\SearchboxTaskbarMode`，在 26H1 受系统保护（ACL 接管后仍被内核拒绝写入）。经查本机 `Search.admx` 存在正式策略 `ConfigureSearchOnTaskbarMode`，改为写 `HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Search` 的 `SearchOnTaskbarMode`（隐藏=0、仅图标=1、完整搜索框=3）。
- `we-6-03`（禁止本地搜索历史记录）：原写受保护的 `SearchSettings\IsDeviceSearchHistoryEnabled`（同样无法写入），改为用户组策略键 `HKCU\SOFTWARE\Policies\Microsoft\Windows\Explorer` 的 `DisableSearchHistory=1`。
- 既有 `gpo-equivalents.yaml` 保留 **42 条**映射，继续由策略注册表键下发。

### 4.2 初测 5 个纯噪声 + 1 个纯噪声失败项重写

| ID | 初测问题 | 本轮修复 |
| --- | --- | --- |
| `xy-1-1` 启用 Administrator | 只写 Edge/OneDrive 噪声 | 改为 `net user Administrator /active:yes`，回读账户启用状态通过 |
| `xy-1-14` 启用 SMB1 | 误写 TrustedInstaller/PnP 服务 | 改为 `dism /online /enable-feature /featurename:SMB1Protocol /all /norestart`（允许 3010） |
| `xy-1-12` 禁远程修改注册表 | 只写 Wosc ETag | 改为 `serviceStart RemoteRegistry=4` |
| `xy-1-31` 关闭密码保护共享 | 只写 SecEdit 临时路径 | 改为 LSA `LimitBlankPasswordUse=0`、`ForceGuest=0`、`EveryoneIncludesAnonymous=1` 与 `LanmanServer\Parameters\RestrictNullSessAccess=0` |
| `xy-2-26` 关闭任务栏缩略图 | 只写 DesktopSpotlight 时间戳 | 改为 `HKCU\Software\Policies\Microsoft\Windows\Explorer\TaskbarNoThumbnail=1`（策略键） |
| `xy-3-10` 关闭休眠 | 只写 Edge PreferenceMACs | 改为 `hibernate` 操作 `enabled: false` |

### 4.3 混合噪声清理与其他重写

- 清理 `xy-1-11/1-15/1-22/1-28/1-40/xy-6-33/xy-8-4/xy-8-15` 及 `xy-7-14` 中的无关 AppCompat/PreInstallTasks/IE GPU/StorageSense/YR 标记/计数器/安全描述符噪声与运行时 `Epoch`。
- `xy-1-6`、`xy-1-44` 去除重复的 `WaaSMedicSvc` 操作；`xy-1-7` 去重并删除硬编码会话后缀服务 `OneSyncSvc_469d1`、`UserDataSvc_469d1`（未登录时不存在导致 exit=1060），保留模板服务 `OneSyncSvc`、`UserDataSvc`（禁用后 `Start=4`）。
- `xy-8-1` 改为 `powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c`（内置高性能计划）。
- `xy-8-4` 改为同时写 `HKU\.DEFAULT` 与 `HKCU` 的键盘 `InitialKeyboardIndicators=80000002`，重启后保持。
- `xy-3-9`（关闭系统预留空间）移除误采集的 `BITS` 服务与 `PerfMMFileName` 操作，改为 DISM 关闭保留存储（BITS 不再在重启后被误判回退）。
- `xy-7-14`（开启 LPD 打印服务）原先用数十条注册表手工拼服务配置，服务控制管理器根本不识别（exit=1060）；改为 DISM 启用 `Printing-Foundation-LPDPrintService` 与 `Printing-Foundation-LPRPortMonitor` 可选功能，重启后两个功能状态均为 `Enabled`。
- 右键扩展持久禁用：`g09-i03`（Defender 菜单）与 `g09-i20`（Work Folders 菜单）改为写 `Shell Extensions\Blocked`（HKLM+HKCU，CLSID 对应扩展名），`g09-i20` 同时删除 `AllFilesystemObjects\shell\LaunchWorkfoldersControl`；`g09-i04` 保持键重命名，在 `regDelete` 根因修复后不再出现源键重现。

### 4.4 删除的不可生效条目

- `g03-i06`（禁用 Defender，`DisableAntiSpyware`）：Win11 26H1 在重启后由系统移除该值，无法持久生效，已从清单与 `item-overrides.yaml` 同步删除。

### 4.5 条件与环境限制显式化

- `we-2-04`（关闭 DEP）在 Secure Boot 开启时系统拒绝修改 `nx`，现已加 `not SecureBootEnabled` 条件，自动跳过并记录原因，不再报失败。
- `we-4-05`（任务栏自动隐藏）依赖 Explorer 生成 `StuckRects3`；增加键存在条件，未生成时自动跳过，符合条目原有说明。
- 组合选项 `g14-i05`（Win10 前 WU 策略）等历史条件在 26H1 不成立，按条件跳过处理。

## 5. 重启回退问题的补偿机制

干净基线首次全量执行后首次重启，实测发现 Windows 在首次安装待重启功能（SMB1/LPD 等）及启动初始化期间会修改部分状态：

1. `wuauserv`（Windows Update）可能被系统从 `4` 恢复为手动 `3`；单独 `sc config` 写入不足以保证首次服务期重启后仍为禁用。
2. `bcdedit hypervisorlaunchtype off` 在首次安装可选功能重启后偶发被清掉（后续普通重启不再清除）。
3. 开机后极短时间内执行 `dism /set-reservedstoragestate /state:disabled` 可能返回 `0x800F0975`（“正在使用保留存储空间时不支持此操作”，保留存储被进行中的服务操作占用）。

处理方式（仅对相应优化项启用，均在清单 `note` 中写明恢复步骤）：

- `xy-1-9` 除服务禁用外创建开机任务 `DesktopOps-ReapplyWuauserv`（SYSTEM 运行，启动延迟 1 分钟，执行 `sc config wuauserv start= disabled`）。
- `we-2-03` 创建开机任务 `DesktopOps-ReapplyBootConfig`（启动延迟 2 分钟，执行 `bcdedit /set {default} hypervisorlaunchtype off`）。
- `we-1-03` 与 `xy-3-9` 创建开机任务 `DesktopOps-ReapplyReservedStorage`（启动延迟 3 分钟，重试 DISM 禁用保留存储）；首次立即执行若成功，任务只是幂等确认。

验证：加入上述机制后，从干净快照完整执行并首次重启，延迟任务全部执行完成，回读 `wuauserv Start=4`、`hypervisorlaunchtype Off`、`ReservedStorageState` 禁用均保持通过。需要注意：这三个优化在恢复默认设置时需按清单备注删除对应计划任务。

## 6. 验证记录

- 代码构建：`dotnet build DesktopOps.sln` → 0 警告 / 0 错误。
- 单元测试：`dotnet test tests/DesktopOps.Infrastructure.Tests` → **799 通过 / 0 失败**（新增 `okExitCodes` 生成与校验、服务回退、幂等 ACL 写入、合并首登 helper 命令等测试）。
- VM 实测证据（`artifacts/` 已 gitignore，仅本地保留，文件名前缀对应上传目录 `artifacts/fulltest/uploads/out/`）：
  - 干净基线首次：`result-fix6.json`（targets 618/618、command 27/27）、`fix6-log.txt`（无 `failed` 行）；
  - 重启后：`result-postreboot6.json`（618/618、27/27）；
  - 幂等复跑：`result-fix7.json`（618/618、27/27）、`fix7-log.txt`（0 `failed`）；
  - 组合项：`combos-summary.json`（49 个 job 全部 `failed=0`、`commandFailed=0`、`error=""`）。

## 7. 交付状态说明

- 本轮修改集中在 `OptimizeCatalogModels.cs`、`OptimizeCatalogLoader.cs`、`OptimizeScriptBuilder.cs`、4 份 `manifests/optimize/**` 清单、`OptimizeScriptBuilderTests.cs`、`OptimizeCatalogLoaderTests.cs` 与本报告。
- 工作区中 5 个 `src/*/packages.lock.json` 的本地变动与本轮修复无关，未纳入处理；尚未创建 git 提交（如需提交请明确指示）。
