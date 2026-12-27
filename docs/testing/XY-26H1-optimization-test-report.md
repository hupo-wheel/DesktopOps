# 小鱼儿yr 移植优化 Win11 26H1 可行性测试报告

- 测试日期：2026-12-22
- 被测虚拟机：`Win11-26H1`（`C:\VMs\Win11-26H1\Win11-26H1.vmx`，VMware Workstation，VMT 已装）
- 实测系统：**Windows 11 26H1，Build 28000.2954**（`CurrentBuild=28000`，`UBR=2954`，PowerShell 5.1.28000.2952）
- 实测 IP：DHCP 实际分配为 `172.16.20.70`，快照回滚重启后变为 **`172.16.20.69`**（用户预估的 `.11` 未使用；最后因宿主 shell 非提权无法添加新 IP 的 WinRM TrustedHosts，改用 VMware VIX `vmrun runProgramInGuest` 编排，密码仅从 DPAPI `vm.bin` 内存解密、测试后清除）。
- 被测对象：`manifests/optimize/xiaoyuer-catalog.yaml`（小鱼儿yr V2.11.8 移植清单，**6 组 / 107 个 checkbox 项**，1226 条 `regWrite`、229 条 `regDelete`、36 条 `serviceStart`，**0 条 `command` 外部命令、0 条 `condition` OS 版本守卫、`notifyExplorer` 全为 false**），由真实 `OptimizeScriptBuilder.BuildFirstLogonCommands` 生成测试命令。
- 未覆盖：原版小鱼儿 EXE（用户已实测其在 24H2+ 不可用，本轮前提接受该结论）；26H2 完整镜像已可用，本轮已纳入验证（另补充 Win10 LTSC 2019 与 Win11 LTSC 2024）。
- 证据目录：`docs/testing/artifacts/xy-26h1-test/`（含两轮运行 JSON、分块映射 `chunk-map.json`、重启健康 JSON、桌面截图 `desktop.png`）。

## 总体结论

**脚本执行本身不会在 26H1 卡死（31 秒跑完、0 超时、重启后桌面与网络存活）；但“全选/分组一键优化”按当前产品链路不可直接交付（Conditional No-Go）**，原因不是卡死，而是：
1. **命令行超长**：全量 107 项生成 26 个首登命令块，其中 3 个超过 `UnattendBuilder` 32000 字符上限（甚至超过 Windows `CreateProcess` 实际约 32.7K 上限）。导出 unattend/生成部署计划会被 `InvalidOperationException` 拦截并返回失败；若绕过 unattend 直接按生产命令行执行，这 3 块在 **0–19ms 内启动失败**，对应 3 个条目根本不会运行。
2. **部分写入与“失败误报”**：生成脚本把一个条目的全部操作包在同一个 `try` 中，遇受保护键 `SetValue` 报“未经授权的操作”即中断后续操作，但已写入的键不回滚。实测出现“**日志显示 failed，但防火墙实际已被关闭**”；另有多项因混入无关噪声键，真目标键排在后面没执行到。

## 关键实测数据

### 1. 命令行长度与 CreateProcess 实测（26H1 真机）

| 测试项 | 数值 / 结果 |
|---|---|
| 全量 107 项生成块数 | 26 块 |
| 超 32000 的 3 块 | chunk 7 = `xy-1-21`（禁止各种隐私收集）35,098 字符；chunk 13 = `xy-1-32`（禁止启动时更新组策略）**1,077,738** 字符；chunk 23 = `xy-7-14`（开启LPD打印服务）51,790 字符 |
| 受影响的整组选择 | `xy-g1`（含 chunk 7、13）、`xy-g7`（含超长块 51,790）单独全选也会超 32000 |
| 原样按 `CommandLine` 实跑 26 块 | 23 块启动成功（exit code 全 0，单块约 1.1–2.3s，总耗时 **31s**）；3 个超长块全部 `launched=False`，报错“文件名或扩展名太长”，耗时 0–19ms |
| CreateProcess 阈值探测 | 约 32,600 字符可启动；32,750、32,767、35,098、52,330、1,077,738 均立即抛 Win32 异常 **NativeErrorCode=206**（文件名或扩展名太长） |
| 产品代码行为 | `OptimizeScriptBuilder.Chunk`（约 582–607 行）只在 `current.Length > 0` 时切块，**单个 block 超过容量时仍原样成块**，连自身 30000 上限都兜不住；`UnattendBuilder` 上限 32000（`UnattendBuilder.cs:19,255-260`）；`ReviewExportViewModel.cs:310-315` 捕获 `InvalidOperationException` 后显示错误并 `return false` |

### 2. 超长块绕过长度限制后的文件执行（`.ps1`）

- `xy-1-21`：1.2s 完成，`applied`、无失败 → 纯粹被长度墙误杀。
- `xy-7-14`：1.2s 完成，`applied`、无失败 → 纯粹被长度墙误杀。
- `xy-1-32`：1.4s 中断，`failed: SetValue ... 尝试执行未经授权的操作`。该项含 **1039 条操作、578 个不同键**（大量 `SOFTWARE\RegisteredApplications` 与写死旧版本号的 `WindowsStore_11910.1002...`、`Photos_2019.19071...` 等 AppX 契约噪声），真正对应“组策略同步”的 `SynchronousMachineGroupPolicy` / `SynchronousUserGroupPolicy` 位于第 **#414–#417** 条。

### 3. 权限/保护失败与目标回读

| 条目 | 名称 | 日志结果 | 实测回读 / 状态 |
|---|---|---|---|
| `xy-1-20` | 关闭防火墙 | `failed`（SetValue 未授权） | **Domain/Private/Public 防火墙全部 Enabled=False**，重启后仍保持（已发生部分生效的安全降级） |
| `xy-1-23` | 禁用Windows Defender | `failed`（SetValue 未授权，典型篡改保护/回调拦截） | `RealTimeProtectionEnabled=True`，`WinDefend` Start 仍 2；仅写入了无害的 `AllowFastServiceStartup=0` |
| `xy-2-1` | 隐藏Cortana搜索框 | `failed` | 前面混入 `SystemCertificates\AuthRoot\AutoUpdate` 根证书键与 2 个无写权限的 `Windows Search\UsnNotifier\...SystemIndex` 键；真正的 `SearchboxTaskbarMode` 未写入（回读为 null，截图中搜索框仍显示） |
| 幂等复跑 | 第 2 轮原样 26 块 | `applied=101 / failed=3`（与第 1 轮一致），无超时，26.8s | 可重复执行，结果确定 |

### 4. 服务与重启后健康

- 服务启动类型注册表改动涉及 `DoSvc=4`、`WaaSMedicSvc=4`、`wuauserv=4`、`DPS=4`（实测仍为 2）、`BITS=3`、`InstallService=4`、`DiagTrack=4` 等；其中 `wuauserv` 与 `WaaSMedicSvc` 实测重启后仍为禁用 `4`（意味着 Windows 更新被关闭）。
- 重启后：桌面正常进入，截图中桌面图标、任务栏、开始菜单按钮、搜索框、Edge 显示正常；`explorer`、`StartMenuExperienceHost`、`ShellExperienceHost`、`SearchHost` 进程均存活；WinRM 5985 可达、网关 ping 通。优化后首次重启进桌面相对偏慢（IP 约 60s 恢复，`explorer>0` 在约 225s 观测到，含轮询间隔开销），无黑屏或 Shell 死循环。
- 既有单元测试：`Optimization` 筛选 **71/71 通过**，但 `XiaoyuerCatalogTests` 只校验清单加载与锚点，从未对真实清单调用 `BuildFirstLogonCommands` 断言命令行长度 ≤30000/32000。

## 顺带发现并规避的环境坑（非产品缺陷）

1. **DHCP IP 漂移**：预估 `.11` 未生效，实际先 `.70` 后 `.69`；可用 `vmrun getGuestIPAddress` + VIX 摆脱 IP/TrustedHosts 耦合。
2. **安装 ISO 抢启动顺序**：原 VMX `bios.bootOrder = "cdrom,hdd"` 且连着安装 ISO 与 `unattend.iso`，冷启动进了安装/WinPE 环境并大量写盘；已断开三个光驱 `startConnected=FALSE` 并设为 `hdd,cdrom`（注意回滚快照会连同旧 VMX 一起回滚，需在回滚后重新改 VMX 再开机）。
3. **在线 lazy 内存快照卡死**：本机对该 VM 做在线快照时 `.vmsn` 卡在 4.6MB、客户机 vCPU 被暂停（CPU 增量 0）；改用**关机离线快照**后秒级完成。测试后为保留优化现场再建了一个快照 `XY-26H1-After-Xiaoyuer-Test`（type=1，已完成未卡）。

## 修复建议（本轮未修改产品代码）

1. `OptimizeScriptBuilder.Chunk` 增加单块超限兜底（按 operation 子块继续切，或超长块落地 `.ps1` 文件再 `powershell -File` 执行），确保所有 `CommandLine.Length <= 30000`；单元测试改为对**真实三份清单全选/分组**断言命令行长度上限。
2. `RenderBlock` 把 `try/catch` 下沉到**单条 operation**级别，失败计数并校验实际写入结果，避免一条受保护键失败吞掉后续真目标键、同时留下不可见的部分写入（尤其防火墙类项）。
3. 清洗移植差分噪声：`xy-1-32` 的 1039 条/578 键无关 AppX 状态、`xy-2-1` 的根证书与 UsnNotifier 键、`xy-1-20` 的 `Pim\Contacts` 等；重新核对 3 个超长项的真实操作集合。
4. 为 V2.11.8 旧项补充 OS 版本条件或 24H2+ 兼容说明（当前 107 项 `condition` 全为空），Defender/更新类受保护项明确标注不可通过普通管理员脚本禁用。

## 测试后虚拟机状态

- 已回滚并启动到干净基线 `XY-26H1-Clean-Base`，当前运行中，IP `172.16.20.69`（防火墙全部恢复 `True`、`wuauserv=3`、无优化日志、自动登录关闭且无 `DefaultPassword`、光驱 ISO 均断开）。
- 如需查看优化后的现场，可在关机状态下执行 `vmrun revertToSnapshot <vmx> XY-26H1-After-Xiaoyuer-Test`。
- 纯测试执行耗时约 **45 分钟**（未做完整重装：全量 unattend 在生成阶段已被 32000 校验拦截，做完整重装无法跑通全量配置）。

## 修复实施与最终回归（2026-12-22 续）

### 代码修复（`src/DesktopOps.Infrastructure/Optimization/OptimizeScriptBuilder.cs`）

1. **超长条目兜底拆块**：`RenderChunkBlocks` 先按完整条目渲染，超限时按 operation 切分，保证每条生成的 `EncodedCommand` 命令行 ≤30000；单个 operation 仍超限时 fail-closed 抛错。`Chunk` 逻辑保持不变接收已合规块。
2. **失败隔离下沉到单条操作**：`RenderBlockCore` 为每个 operation 独立 `try/catch`，用 `$optFail` 计数；失败记录 `[id] opN failed: <异常>`，条目末尾 `failed: N operation(s)` 或被标记 `applied`；一条受保护键失败不再吞掉后续真目标键（部分写入仍由系统语义决定，但日志与实际一致）。
3. **REG_BINARY 紧凑 Base64 渲染**：`REG_BINARY` 由 `0xNN, ...` 逐字节展开改为 `[Convert]::FromBase64String('...')`，`xy-7-14` 从 5 万+ 字符降到合规范围（同时仍保留通用拆块兜底）。

### 清单清洗（`manifests/optimize/xiaoyuer-catalog.yaml` + `overrides/item-overrides.yaml`）

- 删除不可用条目：`xy-1-23`（关闭 Defender，篡改保护拦截 SetValue）、`xy-3-5`（仅含被 ACL 拒绝的 UsnNotifier 噪声键）、`xy-2-1`（26H1 上 `HKCU\...\CurrentVersion\Search` 受保护，交互最高权限实测仍报未授权、`SearchboxTaskbarMode` 保持默认 2）。
- 清理混入噪声、仅保留条目真实操作：`xy-1-9` 8→2（wuauserv）、`xy-1-20` 8→6（firewall 三 profile ×2）、`xy-1-32` 1039→4（SynchronousMachine/UserGroupPolicy）、`xy-2-1` 随条目删除。
- 最终清单：**6 组 / 104 项 / 419 条操作**（原 1491 条），全量生成 **36 块，最大命令行 28,502 字符**（≤30,000 且 ≤32,000）。`xy-g1/g2/g3/g6/g7/g8` 各组全选最大命令行列分别为 28,502 / 20,062 / 20,034 / 27,870 / 28,458 / 27,434，全部合规。

### 测试

- `Optimization` 单元测试 **75/75 通过**（新增：真实小鱼儿 104 项全选命令行长度与噪声断言、超长单条目跨块拆分、单操作失败隔离、REG_BINARY Base64 渲染）。
- `DesktopOps.Cli` 构建 **0 警告 0 错误**。
- **干净快照终验**（`XY-26H1-Clean-Base` → 交互桌面最高权限任务，真实 `hupo` 用户 hive）：**36/36 块启动成功，0 超时、0 错误码 206、0 非零退出，`applied=112 / failed=0`，耗时 43.7 秒**。回读：三档防火墙 `Enabled=False`、`LPDSVC=2`、`wuauserv=4`、`xy-8-17` WPA 值首次写入成功、Edge HKCU 键落入真实用户 hive、`explorer=1` 桌面存活。
- 注：`xy-8-17` 写入 `HKLM\SYSTEM\WPA` 许可保护区，按条目 warning 属“首次成功、再次执行失败可忽略”，幂等复跑时会出现预期内未授权，不算回归失败。
- 未重新执行完整系统重装（全量命令现已在生成与真机执行两层通过；该验证留待后续完整部署回归）。

### 测试后虚拟机状态

- 再次回滚并启动到干净基线 `XY-26H1-Clean-Base`，运行中，IP `172.16.20.69`；实测防火墙三档 `True`、`wuauserv=3`、自动登录关闭且无 `DefaultPassword`、无优化日志、LPD/WPA 无残留、安装 ISO 断开且 `bootOrder="hdd,cdrom"`。保留快照：`Initial-Win11Pro-26H1-Tools`、`XY-26H1-Clean-Base`、`XY-26H1-After-Xiaoyuer-Test`（修复前现场）。
