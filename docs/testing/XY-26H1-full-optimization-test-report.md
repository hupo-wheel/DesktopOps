# Win11 26H1 全量系统优化测试报告

- 日期：2026-12-23
- 测试对象：DesktopOps 系统优化全量条目（Dism++ / Windows11轻松设置 移植 / 小鱼儿yr）
- 测试虚拟机：`Win11-26H1`（Guest `172.16.20.69`，VMware Workstation，VMware Tools 未安装）
- 系统版本：Windows 11 Pro 26H1，zh-CN，DISM 映像版本 `10.0.28000.2954`，Secure Boot 开启
- 结论：293 个条目全量执行并做状态回读；默认选择下 **235 项功能生效**，**4 项部分生效**，**5 项为纯噪声映射（形式成功但语义无效）**，**16 项失败/未生效**，**33 项因条件不满足跳过**；49 个组合选项逐个验证 **45 通过、4 条件跳过、0 失败**；16 项命令状态检查 **15 通过、1 失败**（Secure Boot 禁止关闭 DEP）。

> 说明：本报告区分“脚本日志 applied”“回读状态通过”“条目语义生效”三种口径。日志 applied 不等于设置生效；例如 HKCR 受保护键打开失败会被旧版脚本记为 applied，纯噪声映射也会 applied 但达不到条目名称描述的效果。

---

## 1. 测试范围

| 目录 | 条目数 | 说明 |
| --- | ---: | --- |
| `dismpp-system-optimization` | 162 | Dism++ 系统优化（含 16 个组合项） |
| `win11-easy-optimize` | 27 | Windows11轻松设置 移植（含命令行操作） |
| `xiaoyuer-optimize` | 104 | 小鱼儿yr 系统优化移植（含大量自动转换条目） |
| **合计** | **293** | 组合项共 16 个、49 个选项 |

编译产物：`78` 条首次登录执行命令（每条为 UTF-16LE Base64 编码 PowerShell，最长 28,498 字符，未超过 30,000 限制）；回读期望覆盖 `731` 个注册表目标与 `16` 条命令状态检查；组合项单独生成 `49` 个执行/校验任务。

## 2. 测试方法与判据

1. **立即回读**：首登等价环境执行全量 78 条命令后，读取 `C:\ProgramData\DesktopOps\optimize\first-logon.log`，并用独立校验脚本逐项回读 731 个目标 + 16 条命令状态。
2. **重启后回读**：重启虚拟机并自动登录后再次回读，验证持久化。
3. **幂等复跑**：相同全量脚本再次执行后回读，验证可重入与幂等。
4. **组合项逐个验证**：对 49 个选项分别执行“该选项命令 → 立即回读”，不共享最终状态。
5. **提权/普通权限诊断**：直接检查失败注册表项的 ACL、读写权限、键是否存在、服务 START 值、bcdedit/powercfg/dism/netsh 的实际输出。

修正后的回读脚本对 `REG_EXPAND_SZ` 使用 `DoNotExpandEnvironmentNames` 原始值比较，并修正了休眠状态、WFP 网络事件、DISM 保留存储、TCP 模板、环回 MTU、防火墙规则等命令检查。

### 2.1 期望引擎误报说明

- 未满足条件的 skipped 条目仍生成回读目标 → 产生 **66** 个假失败（已从真实失败中剔除）。
- `regMove` 的目标键存在性对源键不存在的可选条目同样生成 `keyPresent` → 3 个假失败：`g05-i18`(.rmvb)、`g05-i19`(.ape)、`g09-i02`(lnkfile)。
- 系统易变值（任务栏状态、组件分类 Implementing、GameDVR KGLRevision）被系统覆盖 → 3 个噪声失败（`xy-1-2` 2 个、`xy-1-3` 1 个）。

## 3. 总体结果

### 3.1 293 个默认条目

| 分类 | 数量 | 说明 |
| --- | ---: | --- |
| 功能生效 | **235** | 234 项 applied 且回读通过 + `xy-8-17`（二次执行日志失败但回读值已生效，清单已有 warning） |
| 部分生效 | **4** | `g09-i04`、`g09-i20`（目标重命名键已生成，源键仍存在）；`xy-1-2`、`xy-1-3`（核心设置生效，噪声值失败） |
| 形式成功但语义无效 | **5** | 纯噪声映射，见 5.3 |
| 失败 / 未生效 | **16** | 脚本或命令执行失败 15 项 + `g05-i07`（applied 但 4 个目标全未生效） |
| 条件不满足跳过 | **33** | 当前 Win11 26H1 环境不适用，见 5.4 |
| **合计** | **293** | 235 + 4 + 5 + 16 + 33 = 293 |

日志口径：`idempotent2-log.txt` 中 applied=244、failed=16、skipped=33。

### 3.2 回读目标（731）与命令检查（16）

- 回读：**621 通过 / 110 失败**（`result-idempotent2.json`）。
  - 110 个失败中：66 个 skipped 条件误报、3 个可选 regMove 误报、3 个易变噪声值、**38 个真实未生效目标**（16 项失败条目的 29 个目标 + `g05-i07` 4 个 + `g09-i04` 2 个 + `g09-i20` 3 个）。
- 命令状态检查：**15 通过 / 1 失败**。失败项为 `we-2-04`（DEP `bcdedit /set {current} nx AlwaysOff`，实际 `nx=OptIn`）；诊断确认 Secure Boot 策略禁止修改 BCD 的 nx 值。

### 3.3 重启后与幂等对比

| 阶段 | 回读通过 | 命令检查 |
| --- | ---: | ---: |
| 立即回读 | 620/731 | 15/16 |
| 重启后回读 | 612/731 | 15/16 |
| 幂等复跑回读（修复后 bundle） | 621/731 | 15/16 |

重启后由通过变为失败的 8 个目标（5 项）：

| 条目 | 目标数 | 重启后实际 | 原因 |
| --- | ---: | --- | --- |
| `g09-i03` | 3 | EPP 扩展源键重现 | 资源管理器/系统重新注册右键扩展键 |
| `xy-8-4` | 1 | `InitialKeyboardIndicators=0` | 登录阶段系统重写小键盘状态 |
| `g03-i06` | 1 | Defender `DisableAntiSpyware` 值消失 | 系统/Defender 恢复策略 |
| `xy-7-14` | 2 | `Epoch=207`（期望固定 205） | 系统运行时递增的时间戳噪声 |
| `xy-1-9` | 1 | `WUAUSERV Start=3` | Windows 恢复 Windows Update 服务启动类型 |

幂等复跑修复了 `g04-i13`、`xy-1-25`、`we-4-05` 等写权限问题；同时观测到 `g09-i04` 在重启后通过、但幂等复跑触发 Explorer 重启后源键再次出现，说明该类“重命名右键菜单键”会被系统/Explorer 重建，**不能视为可靠持久生效**。

### 3.4 组合项（49 个选项）

逐个执行并立即回读：**45 通过、4 跳过、0 失败**。跳过项来自 `g14-i05`（将 Windows Update 自动更新调整）的 4 个选项，其条件为 `OS < 6.4` 且策略 AUOptions 不存在；在 Win11 26H1 上条件不成立。其余组合项（任务栏搜索框、任务栏按钮合并、JPEG 质量、通知中心、通知区域图标、输入法模式、Win11 更新/转储/任务栏对齐/任务栏行数）各选项回读全部通过。明细见 `artifacts/fulltest/results/analysis-combos.txt`。

## 4. 组策略覆盖

- `manifests/optimize/gpo/gpo-equivalents.yaml` 共 **42** 条 GPO 等价映射（不依赖 LGPO.exe，直接写入策略注册表键），其中 **35 条被实际条目引用**，**7 条历史映射未被引用**（桌面图标 4 条、旧版 WU AUOptions 3 条）。
- 共 **35 个条目**命中 GPO 映射：dismpp 16、win11-easy 3、xiaoyuer 16。
- 本轮新增 13 条映射并全部命中条目：
  - 防火墙：`gpo:firewall-public`、`gpo:firewall-public-001`（`g16-i02`、`xy-1-20`）
  - IE：`gpo:ie-suggested-sites`、`gpo:ie-firstrun-shown`、`gpo:ie-firstrun-complete`、`gpo:ie-open-foreground`、`gpo:ie-popups-new-window`、`gpo:ie-invalid-signatures`、`gpo:ie-no-update-check`（`g11-i02`、`g11-i06`、`g11-i07`、`g11-i13`、`g11-i14`、`xy-6-4`、`xy-6-5`、`xy-6-9`、`xy-6-12`、`xy-6-15`、`xy-6-21`）
  - 任务栏/人脉：`gpo:taskbar-lock`、`gpo:people-band`（`g01-i07`、`g01-i09`）
  - 商店推广：`gpo:consumer-preinstalled-apps`、`gpo:consumer-silent-apps`（`g04-i04`、`g04-i08`、`xy-1-13`）

完整命中清单见 `artifacts/fulltest/results/gpo-coverage.txt`。

## 5. 未正确运行 / 无法生效 / 无法执行汇总

### 5.1 脚本/命令失败项（日志 failed，16 项）

| ID | 名称 | 期望 | 实际 | 实现 | 原因 | 建议 |
| --- | --- | --- | --- | --- | --- | --- |
| g08-i01 | 隐藏导航窗口中的库 | HKCR ShellFolder Attributes 设置掩码位 | `open key failed`，键值未变 | 注册表 | 键 Owner=TrustedInstaller，Administrators 仅 ReadKey | 不支持普通管理员写入；需 TrustedInstaller 令牌或标记环境受限 |
| g08-i02 | 隐藏导航窗口中的收藏夹 | 同上 | `open key failed` | 注册表 | 同上 | 同上 |
| g08-i04 | 隐藏导航窗口中的网络 | 同上 | `open key failed` | 注册表 | 同上 | 同上 |
| g08-i05 | 隐藏导航窗口中的可移动设备 | 同上 | `open key failed` | 注册表 | 同上 | 同上 |
| g08-i07 | 隐藏导航窗口中的快速访问 | 同上 | `open key failed` | 注册表 | 同上 | 同上 |
| g17-i03 | 禁用诊断服务 | `Services\DPS Start=4` | `open service key failed`，实际 2 | 注册表 | DPS 键 Administrators 仅 ReadKey，SYSTEM FullControl | 改由服务控制 API/TrustedInstaller，或标记受限 |
| g17-i09 | 禁用 NTFS 链接跟踪服务 | `TrkWks Start=3` | `open service key failed`，实际 2 | 注册表 | Administrators 仅 ReadKey | 同上 |
| g21-i06 | 禁用 CBS 日志 | `EnableLog=0` | `open key failed`，实际 1 | 注册表 | CBS 键 TrustedInstaller 独占写 | 标记受限/TrustedInstaller |
| g21-i07 | 禁用 Delta Package Expander 日志 | `EnableDpxLog=0` | `open key failed`，实际 1 | 注册表 | CBS 键 ACL | 同上 |
| g21-i09 | 禁用组件堆栈文件备份 | `DisableComponentBackups=1` | `open key failed`，值不存在 | 注册表 | SideBySide\Configuration 键 ACL | 同上 |
| we-2-04 | 禁用数据执行保护（DEP） | `bcdedit nx AlwaysOff` | 退出码 1，实际 `nx=OptIn` | 命令 | Secure Boot 策略禁止修改 nx（“该值受安全引导策略保护”） | 执行前检测 Secure Boot，开启时跳过并提示需关闭安全启动 |
| xy-1-10 | 禁用诊断策略服务 | `Services\DPS Start=4` | `open service key failed`，实际 2 | 注册表 | 同 g17-i03 | 与 g17-i03 合并处理 |
| xy-1-14 | 启用 SMB1 文件共享支持 | 误映射为 PnP/Winlogon/TrustedInstaller 服务项 | 4 个操作失败，实际未启用 SMB1 | 注册表 | **目录转换错误（纯噪声）** + TrustedInstaller ACL | 重写 override：改为 SMB1 可选功能/`mrxsmb10`/`LanmanServer\Parameters\SMB1` 等真实项 |
| xy-1-39 | 将网络连接设为按流量计费 | `DefaultMediaCost Default/Ethernet/WiFi=2` | `open key failed`，实际 1 | 注册表 | DefaultMediaCost Owner=TrustedInstaller，仅 Wcmsvc/TrustedInstaller 可写；并混入 SecEdit 临时路径噪声 | 使用受支持的 API（如按连接配置）或 TrustedInstaller；清理噪声操作 |
| xy-8-1 | 启用高性能电源计划 | 修改 Ultimate Performance GUID 下 8 个子项 | 8 次 `open key failed`，键不存在 | 注册表 | 干净系统不存在该方案的子项，且方案 GUID 根键无目标设置项 | 先 `powercfg -duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61` 再设置，或改用 `powercfg /setactive` |
| xy-8-17 | 关闭 Office 非正版横幅弹窗 | 写 `SYSTEM\WPA\...` 默认值 | 二次执行 `SetValue` 无权限；**回读值与预期一致** | 注册表 | 首次写入后系统许可保护锁定该值；清单 warning 已说明 | 保留为一次性写入：检测到值已匹配时直接视为成功，不回读失败 |

说明：`g17-i09`、`g21-i06/07/09`、`xy-1-10`、`xy-1-39`、`xy-1-14` 等同时有 1~3 个回读目标失败，已在 38 个真实失败目标内统计。本表中 `xy-8-17` 的回读值为预期值、实际上已生效，故 3.1 节将其归入“功能生效”；失败类 16 项 = 本表除 `xy-8-17` 外的 15 项 + 5.2 节 `g05-i07`。

### 5.2 日志 applied 但回读未通过（8 项，含 3 项误报）

| ID | 名称 | 结果 | 实现 | 原因 | 建议 |
| --- | --- | --- | --- | --- | --- |
| g05-i07 | Shift+右键“在此处打开命令窗口” | 4 个目标全失败：`HideBasedOnVelocityId` 仍在、`ShowBasedOnVelocityId` 缺失 | 注册表 regMove 值 | 旧版脚本写源键失败时静默跳过导致误记 applied；实际 HKCR `Directory\shell\cmd` 属 TrustedInstaller，Admins 仅 ReadKey | 已在 `OptimizeScriptBuilder` 修复为“先只读探测值存在→写打开失败则抛错”，单测 62 通过；需 TrustedInstaller 才能生效 |
| g09-i04 | 禁用磁盘“启用 BitLocker”右键菜单 | 目标 `Drive\-shell\encrypt-bde(-elev)` 已生成，但源键 `Drive\shell\encrypt-bde(-elev)` 仍存在（2 个失败） | 注册表 regMove 键 | 重命名后源键被系统/Explorer 重建；重启后曾通过，幂等复跑 Explorer 重启后重现 | 需改为删除/禁用并确认不会重建，或在最终重启后再校验 |
| g09-i20 | 禁用“工作文件夹”右键菜单 | 4 个目标键中 3 个源键仍存在（3 个失败） | 注册表 regMove 键 | 同上，源键被重建 | 同上 |
| xy-1-2 | 禁用 SmartScreen | 核心策略通过；2 个噪声值失败：`TaskbarStateLastRun`、`Implementing` | GPO：`gpo:smartscreen-legacy` + 注册表 | 噪声注册表值为系统易变状态，写入后被系统覆盖 | 清理小鱼儿yr目录中 OneDrive/TaskbarState/Component Categories 噪声操作，保留 SmartScreen 策略 |
| xy-1-3 | 禁用传递优化内容 | DoSvc=4 通过；`KGLRevision` 噪声值失败 | 注册表 | GameDVR `KGLRevision` 被系统改写 | 清理 GameDVR KGLRevision/KGLToGCSUpdatedRevision 噪声操作 |
| g05-i18 | 关闭视频文件缩略图预览 | 仅 `.rmvb\-ShellEx` 1 个目标失败；其余全部通过 | 注册表 regMove 键 | `.rmvb\ShellEx` 源键不存在，可选目标期望误报 | 调整期望引擎：源键不存在时不要求目标键存在 |
| g05-i19 | 关闭音乐文件图片预览 | 仅 `.ape\-ShellEx` 1 个目标失败 | 注册表 | `.ape\ShellEx` 源键不存在，误报 | 同上 |
| g09-i02 | 禁用可执行文件兼容性疑难解答右键菜单 | 仅 `lnkfile\...\Compatibility` 目标键失败；其余通过 | 注册表 | `lnkfile` 源键不存在，误报 | 同上 |

### 5.3 形式成功但语义无效 / 纯噪声映射（5 项 applied + 1 项已列失败）

| ID | 名称 | 当前实际写入 | 实际效果 | 实现 | 原因与建议 |
| --- | --- | --- | --- | --- | --- |
| xy-1-1 | 启用 Administrator 账户 | Edge PreferenceMACs、OneDrive 注册表值、删除 OneDriveSetup | **不会启用 Administrator 账户** | 注册表（误映射） | 清单注明“1 个操作因类型不支持已省略”，省略的正是账户操作；需改为真实账户启用操作（如 net user / 策略）并删除噪声 |
| xy-1-12 | 禁用远程修改注册表 | 仅写 `Wosc\...\ESU` 的 ETag 两个值 | **不会禁用远程注册表** | 注册表（误映射） | 重写为 RemoteRegistry 服务禁用或 `System\CurrentControlSet\Control\RemoteRegistry` 策略，清理 Wosc 噪声 |
| xy-1-31 | 关闭密码保护共享 | 仅写 `SecEdit` 的 `LastUsedDatabase/TemplateUsed` 临时路径 | **不会关闭密码保护共享** | 注册表（误映射） | 重写为 `LanmanServer\Parameters\restrictnullsessaccess=0` / `EveryoneIncludesAnonymous` 或共享策略，清理 SecEdit 路径噪声 |
| xy-2-26 | 关闭任务栏缩略图预览窗口 | 仅写 `DesktopSpotlight\Maintenance` 时间戳 | **不会关闭缩略图预览** | 注册表（误映射） | 重写为 `Explorer\Advanced\TaskbarThumbnails`/`IconsOnly` 等相关项，清理 DesktopSpotlight 噪声 |
| xy-3-10 | 关闭系统休眠功能 | 仅写 Edge PreferenceMACs 两个值 | **不会关闭休眠**（本机也未执行 powercfg） | 注册表（误映射） | 重写为 `hibernate` 操作（参考 `g21-i05`），清理 Edge 噪声 |
| xy-1-14 | 启用 SMB1 文件共享支持 | 见 5.1，误写 TrustedInstaller/PnP 项 | **不会启用 SMB1** | 注册表（误映射） | 重写为真实 SMB1 选项/服务配置 |

另外 8 项虽核心目标生效，但混入无关噪声注册表写入（建议统一清理）：`xy-1-11`（AppCompatFlags/ConsumerESU）、`xy-1-15`（PreInstallTasks 删除项）、`xy-1-22`（IE GPU/NoDriveTypeAutoRun/mshta 遥测）、`xy-1-28`（StorageSense 缓存/时间戳）、`xy-1-40`（`YR.IMREG` 厂商标记）、`xy-6-33`（SMB1ClientCounter）、`xy-8-4`（`YR.Num` 厂商标记）、`xy-8-15`（SMB1ServerCounter/Wbem/Winmgmt 噪声）。明细见 `results/xiaoyuer-issues.txt`。

### 5.4 条件不满足跳过项（33 项，非失败）

主要是当前 Win11 26H1 干净环境不存在对应条件：旧版 IE 策略（g11-i09/i10、g14-i07/08/09）、3D/画图/公文包/Groove/NVIDIA/Intel 等第三方或已移除右键扩展（g06-i01/02、g08-i03、g09-i01/06/08/09/11/12/14/15/21/22/24）、家庭组/SMB1 旧协议（g16-i04、g17-i07）、教育版水印（g05-i12）、任务栏特定项（g01-i03/i10、g02-i03、g05-i09/i10/i16、g08-i06）、商店策略条件（g03-i03）、Win10 以前更新策略（g14-i05 的 OS<6.4 条件，4 个组合选项全部跳过）。完整清单见 `results/lists-extra.txt`。

### 5.5 其他观察

- `we-3-02`（阻止 Windows 搜索联网防火墙规则）：首次执行时“删除不存在规则”的 netsh 退出码为 1，脚本曾记 failed；规则实际添加成功、回读通过，幂等复跑已记 applied。建议对删除规则命令容忍“没有匹配规则”返回码。
- `we-2-03`（VBS 相关）：`hypervisorlaunchtype off` 与 `vsmlaunchtype off` 回读通过；仅 `we-2-04` 的 DEP nx 受 Secure Boot 限制。
- 测试脚本/校验器本轮修复：`regBitSet`、`regDelete` 值分支、`regMove` 值分支写权限；`regMove` 值分支增加只读探测避免静默误记；`run-full.ps1` PowerShell 5.1 大对象 OOM；`run-combos.ps1` 顶层 JSON 数组 `@()` 单元素误判；校验器 `REG_EXPAND_SZ` 原始值、休眠/WFP/DISM/TCP/环回 MTU 检查。

## 6. 验证

- `dotnet build DesktopOps.sln`：0 警告、0 错误。
- `dotnet test tests/DesktopOps.Infrastructure.Tests --filter "FullyQualifiedName~Optimize"`：62 通过、0 失败（含新增 `regMove` 值分支测试）。

## 7. 证据文件

- 回读结果：`artifacts/fulltest/results/result-immediate.json`、`result-afterreboot.json`、`result-idempotent2.json`
- 执行日志：`immediate-log.txt`、`idempotent2-log.txt`、`idempotent2-run.json`
- 条目分析：`analysis-items.txt`、`analysis-combos.txt`、`gpo-coverage.txt`、`xiaoyuer-issues.txt`、`lists-extra.txt`
- 组合校验：`results/combos-verify/*.json`、`results/combos-done.json`
- 提权诊断：`remote-out.txt`（ACL/服务/bcdedit/电源/网络实际输出）
- 原始上传：`artifacts/fulltest/uploads/out/`（已忽略，不入库）
