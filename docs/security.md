# 安全模型：闸门、确认串与凭据

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下文简写为“管理员（非终末地）”。

一句话原则：**默认拒绝，不会乱来**。所有会改系统的动作，默认都停在“只看计划”的模式；要真动手，必须层层明确放行。

## 1. 闸门：为什么默认不会动系统

### 1.1 命令行里的二选一

所有会改东西的命令，都必须显式写两个参数之一，少写或同时写都会被拒绝（退出码 2）：

```text
--dry-run           演练：只出计划、只做只读探测、零写入
--allow-mutations   真实执行：允许写入
```

可以把它理解成两道必须同时想清楚的开关：

- **“不演习”**：明确表示这次不是演练；
- **“允许修改”**：明确表示允许改系统。

在命令行里，这两个意思合成了一个 `--allow-mutations` 参数；在界面里，对应的是“允许修改”之类的开关加二次确认弹窗。无论哪种入口，**默认值都是“只演练、不动手”**。

### 1.2 红线步骤要逐条批准

有些步骤被清单标成红线（`requiresApproval: true` 或代码里的红线 ID），就算写了 `--allow-mutations`，也要逐条加上 `--approve <步骤ID>` 才会执行；没批准的步骤状态是 `Skipped`，并且**不会发起任何远程调用**。

当前 P4-B 在线后配置的红线步骤：`B11`（secedit 实写）、`B71`、`B72`、`B80`、`B85`、`B86`、`B89`。`--approve` 可以写多次，支持前缀（如 `--approve B11` 或 `--approve B80-`）。

### 1.3 部署三重闸门

`deploy` / `pe-guided` 这条破坏性路径有三重闸门：

1. **规划**（`deploy --plan`）：只读探测，只写本地计划 JSON，不写目标机、不导缓存；
2. **授权**：真实执行必须 `--allow-mutations`，并带上主确认串与 BCD 确认串；
3. **批准**：宿主机段/部署段各自按命令要求显式执行（宿主机段需 `--stage host`，PE 内由 `pe-guided` 的 `--auto` 或人工输入完成）。

### 1.4 其它 UI 闸门

- `unattend.xml` 导出、离线注册表注入等界面操作：默认干跑，真实写入需要二次确认；离线注册表注入要求 `DryRun=false` 且 `AllowMutating=true`。
- `debloat`、`drivers backup/prepare/fetch`：同样强制 `--dry-run` 或 `--allow-mutations` 二选一；`drivers fetch` 真实下载还需额外 `--allow-vendor-download`，未在清单钉住 SHA-256 的驱动包不下载并回退备份。
- `pe build`、`pe boot register/unregister`：默认只出计划，`--allow-mutations` 才真正写 WIM 或 BCD。
- 「软件安装」：本机检测只读（注册表 Uninstall + Appx/MSIX、`detect.filePaths` 与联网版本查询）；更新与一键更新需确认后逐个下载安装，不自动重启；卸载前二次确认：常规条目调用 Windows 程序和功能卸载命令或 Appx 卸载通道（`Remove-AppxPackage`），找不到卸载命令时打开「程序和功能」；对清单显式声明 `uninstall`（仅 `pip` / `uvTool` 白名单、包名禁前导短横线）且无注册表/Appx 匹配项的条目，弹窗展示具体命令后通过 `IProcessRunner` 执行 `python -m pip uninstall -y <包名>` 或 `uv tool uninstall <包名>` 并复核结果。Scoop 本体禁止声明自动包卸载，卡片也不显示卸载按钮，手动 `scoop uninstall scoop` 会连带移除全部 Scoop 应用，须由用户自行确认执行。清单加载时交叉校验 `uninstall.packageName` 必须与 `pip install` / `uv tool install` 的包名一致，不一致直接拒绝加载（fail-closed）；纯 `filePaths` 命中且无 `uninstall` 规则的条目，服务层只返回手动卸载提示、不执行任何进程。
- 「系统清理」：进入页面后台只读扫描；界面默认勾选低/中风险项，高风险项不默认勾选且执行前二次确认；CLI 默认 dry-run，`--apply` 才真实执行，`requiresConfirmation` 项必须列入 `--confirm`。清单加载 fail-closed：路径越界、通配符落在受保护路径、命令不在白名单、未知操作类型都会拒绝整份清单；`pythonScript` 仅允许 `manifests/cleanup/scripts/` 下相对 `.py` 路径，缺失内置 Python 运行时即失败，脚本内 `pnputil`/PowerShell 子进程不绕过路径与候选过滤规则。
- 「小工具」处理器：默认 dry-run 只返回计划不改系统；真实执行需显式确认（界面弹窗、CLI `--confirm`）。Python 处理器经 `IProcessRunner` 调用随包 embeddable Python 子进程，脚本仅允许位于 `manifests/tools/scripts/` 内的相对 `.py` 路径。`download-install` 仅接受清单内 HTTPS 固定地址与 SHA256，经加权选路下载校验后才运行安装程序（参数为空为交互向导），安装后自动探测；`link` 仅打开 HTTPS 页面（OldNewExplorer 不代下、成品主题仅跳转 zhutix.com）；`font-changer` 基于 noMeiryoUI（MIT）移植，执行前备份原字体，检测到 MacType 时阻止执行；`profile-relocation` 执行前自动备份注册表（常用文件夹值写入 JSON、完整迁移先 `reg export` ProfileList 键），所有文件复制与注册表写入经 `IProcessRunner`（robocopy / reg），先复制校验再改注册表，禁止迁移当前正在使用的配置文件，目标目录不得与当前家目录/系统目录重叠，原文件默认保留且支持恢复上次迁移。第三方主题/字体修改属高风险，界面与清单均要求二次确认并提示创建还原点。

## 2. 确认串：两把“共鸣密钥”

部署执行前，必须提供两把互相独立的钥匙，对不上就不干活。

### 2.1 主确认串 `DEPLOY-R-*`

格式：

```text
DEPLOY-R-<磁盘号>-<分区号>-<卷标或序列号后4位>-<容量GB>
例：DEPLOY-R-0-3-WINDOWS-63
```

构造规则（与源码 `DeployConfirmTokens` 一致）：

| 要素 | 规则 |
|---|---|
| 磁盘号 | 目标磁盘序号（≥ 0） |
| 分区号 | 目标 Windows 分区号（≥ 1） |
| 卷标/SN 判别串 | 优先用分区卷标做清洗：只保留字母、数字、`.`、`_` 和中文，长度 1–32，去掉空格和短横线；为空或清洗后为空则回退为 `WINDOWS`。卷标不可用时可改用序列号后 4 位作为判别串 |
| 容量 GB | 目标分区容量（字节）除以 1024³，**向下取整**；容量不足 1 GB 直接报错 |
| 比较方式 | 严格字符串比较（`Ordinal`），**区分大小写**，只在首尾去空白 |

用户从哪里抄确认串：`deploy --plan` 的输出里会打印“确认串样例”；`pe-guided prepare` 写计划时由 `--discriminator` 与 `--capacity-gb` 等参数决定。

### 2.2 BCD 覆盖确认串

固定为：

```text
BCD-OVERWRITE-OK
```

它与主确认串**分开输入**，同样区分大小写。为什么需要它：方案 R 会在 UEFI 下清理旧 BCD 并重建，这属于“覆盖引导”的风险操作，必须单独表一次态。

### 2.3 给几次机会

`pe-guided` 的 `manual` 模式下，人工输入确认串最多允许 **3 次**；连续对不上就 fail-closed 退出。`auto` 模式把确认串固化进计划，但计划里的串必须与四要素完全匹配，并且 PE 侧命令行还要带 `--auto` 才算数；`probe` 模式不需要确认串，因为它根本不写盘。

## 3. 部署拒绝规则一览

`deploy --plan` 会按下面三组规则逐条评估，任何一条 `Blocked` 都会阻断并写明原因（来源：`DeployRuleCatalog`）。

### 通用集 C01–C09

| ID | 规则 | 性质 |
|---|---|---|
| C01 | 目标主机必须显式指定且非本机 | 阻断 |
| C02 | 目标磁盘必须是 GPT，且系统以 UEFI 启动 | 阻断 |
| C03 | 目标磁盘必须在线且可写 | 阻断 |
| C04 | 目标磁盘是当前运行系统盘：规划态只警告，执行态（WinPE）阻断 | 阻断（分场景） |
| C05 | Windows 分区容量不得低于清单下限（`p4c/deploy.yaml` 当前为 20 GB） | 阻断 |
| C06 | 映像格式 WIM/ESD 都可直接 `/Apply-Image` | 说明 |
| C07 | 执行前必须提供四要素主确认串 | 阻断（执行态） |
| C08 | 缓存命中必须通过元数据与实际文件哈希双重校验 | 阻断 |
| C09 | 必须以管理员运行（Windows 系统权限，非终末地）并以 DISM 为索引主路径；未提权硬阻断，退出码 2 | 阻断 |

### 方案 R 集 R01–R06

| ID | 规则 | 性质 |
|---|---|---|
| R01 | 恰好唯一合法 ESP 才自动采用；0 个阻断；多个必须用户指定 | 阻断 |
| R02 | 选定 ESP 必须写入部署计划，执行前复测一致 | 阻断（执行前复核） |
| R03 | 保留布局必须存在 MSR 分区 | 警告 |
| R04 | 恢复分区应紧邻 Windows 分区且空间足够（清单：≥ 990 MB、可用 ≥ 250 MB） | 警告 |
| R05 | BCD 覆盖风险必须独立输入 `BCD-OVERWRITE-OK` | 阻断（执行态） |
| R06 | 主确认串必须符合四要素格式并完全一致 | 阻断（执行态） |

### 制备集 P01–P06

| ID | 规则 | 性质 |
|---|---|---|
| P01 | ISO 只读挂载必须在 `finally` 卸载，禁止残留 | 阻断 |
| P02 | wimcache 以 ISO SHA256 为键，ISO 变了整条缓存作废重建 | 说明 |
| P03 | 缓存盘空间不足必须阻断并提示所需空间 | 阻断 |
| P04 | features 仅 NetFx3：缺源跳过并警告，禁止联网下载 | 警告 |
| P05 | MCT 加密 esd 不支持离线挂载：NetFx3 跳过并进人工待办 | 警告 |
| P06 | 破坏性操作必须满足三重闸门（`--dry-run` 与 `--allow-mutations` 互斥） | 阻断 |

## 4. 管理员权限（Windows 的，不是终末地的）

| 位置 | 要求 |
|---|---|
| 主程序 `DesktopOps.App.exe` | 清单写死 `requireAdministrator`；启动即弹 UAC，拒绝就进不去 |
| 命令行 CLI | 部分命令需要管理员（Windows 系统权限，非终末地）：`deploy`（C09 硬阻断，退出码 2）、`pe boot register`（写 BCD）、`pe build`（DISM 挂载）、`image inspect`（只读挂载 ISO）、DISM 索引读取等 |
| 脚本 `bootstrap.ps1` | 非管理员（非终末地）时会自动提权重启（UAC 取消则退出码 2） |
| 安装器 | `PrivilegesRequired=admin`，因为它要写 `Program Files\DesktopOps` |

为什么必须提权：DISM 挂载、BCD 编辑、写系统策略这些 Windows API 本身就要提权——和终末地那边没有任何关系，纯粹是 Windows 的规矩。

## 5. 凭据与敏感信息

### 5.1 DPAPI 凭据（远程/测试用）

- 登记：`powershell -ExecutionPolicy Bypass -File scripts\vm-credential.ps1 -Name vm`
- 交互输入用户名与密码（密码用 `Read-Host -AsSecureString`），用 Windows DPAPI **CurrentUser 作用域**加密，写到 `C:\ProgramData\DesktopOps\credentials\<Name>.bin`；
- 名字只允许字母数字开头、总长 1–64，可用 `.` `_` `-`；
- 写完后用 `icacls` 取消继承，只授予当前 Windows 账户完全控制；
- 解密只发生在本地 PowerShell 子进程内，C# 只拿到文件路径；明文不进仓库、不进日志、不进报告；
- 换 Windows 用户后密文解不开，需要重新登记。

### 5.2 `unattend.xml` 里的密码

Windows 应答文件规范要求账户密码以节点形式写进 `unattend.xml`（非空密码会做 UTF-16LE Base64 编码，`PlainText=false`）。所以：

- 导出的 `unattend.xml` 就在 `C:\ProgramData\DesktopOps\unattend\<时间戳>\`，导出后权限收紧为 Administrators + SYSTEM（都是 Windows 账户，与终末地无关）；
- 界面预览默认把 Password/Value 遮成 `******`，要核对明文得手动勾“显示密码明文”；
- `preview.diff.txt`、`generation-report.json`（`secretsRedacted=true`）、日志与证据文件都不含密码明文；
- 用完的导出目录请自行清理。

### 5.3 日志脱敏

- 日志文件：`C:\ProgramData\DesktopOps\logs\desktopops-yyyyMMdd.jsonl`；界面「日志」页实时同步，最多保留 2000 条；
- 报告与证据：`--evidence <dir>` 下的 `report.json`/`report.html`，以及 `docs\testing\artifacts\<时间戳>\` 里的逐次调用记录，均做脱敏处理；
- 远程调用记录包含：目标主机、脚本名、脚本哈希、开始/结束时间、退出码、耗时、重试次数；失败信息也脱敏。

## 6. 联网行为

| 场景 | 会不会联网 | 说明 |
|---|---|---|
| 镜像获取（HTTP/HTTPS） | 会 | 用户主动填地址；匿名下载，URL 里不允许带用户名密码 |
| 镜像获取（ED2K/BT） | 会 | 走用户粘贴的链接与 `manifests/ed2k/servers.yaml` 里的服务器；Aria2 Next 仅监听本机回环随机端口，RPC 密钥写入临时配置且不进入日志；ED2K 默认通过 UPnP 在路由器上映射随机端口以争取 High ID，退出时关闭 |
| 软件安装下载、源探测与状态检测 | 会 | 按 `manifests/software/catalog.yaml` 的官方/开源来源或 GitHub 镜像下载，执行下载完整性校验（`download.sha256`、GitHub Release API digest；二者都有须一致，HTML 回退与 Scoop 引导脚本必须有固定 sha256；`scoop` 脚本 URL 固定 commit），并对 Scoop 本体源、main bucket、pip 索引镜像组做健康/测速探测（CN 优先、全部镜像失败回退官方源；空响应与非索引 HTML 错误页判为不健康）；进程日志对 URL 凭据与 token/password 等键值脱敏；装后写 pip 源时若环境变量 `PIP_INDEX_URL` 非空，pip 优先用该环境变量并给出提示（与 pip 官方优先级一致：命令行 > 环境变量 > 配置文件）；`Profile.ps1` 原子替换并保留 `.desktopops.bak` 备份，畸形受管标记拒绝改写。状态检测查询 GitHub Release / winget 最新版本（只读查询，20 分钟内存缓存仅作用于这两类版本查询；下载与源选路缓存由 `routePolicy.cacheMinutes` 控制） |
| 驱动更新比对/抓取 | 会 | 按 `manifests/drivers/vendor-sources.yaml` 允许的官方更新源（当前为 Microsoft Update Catalog）与 Windows Update 查询、下载驱动包；真实下载需显式放行并校验 SHA-256 |
| 小工具官方下载 | 会 | 仅对清单内的 `download-install` 条目按官方地址与 SHA256 下载（UltraUXThemePatcher 4.6.1、MacType 官方安装包） |
| `bootstrap.ps1` 在线模式 | 会 | winget 或 `https://dot.net/v1/dotnet-install.ps1` |
| `bootstrap.ps1 -Offline` | 不会 | 只用 `packages\` 里的离线载荷 |
| 远程命令 | 只连用户显式指定的目标机 | 拒绝 localhost/本机名/本机 IP，无默认目标 |
| NetFx3 / 部署 features | 不会 | 缺源跳过，禁止联网下载 |
| 修改 WinRM 客户端配置（TrustedHosts 等） | 不会自动改 | 属于环境红线，必须人工批准后自己配置 |
| 程序后台偷跑联网 | 不会 | 所有联网都发生在上述用户主动发起的操作里 |

## 7. 用完想回滚怎么办

- `remote configure` 写入的东西：`remote rollback --target <主机> --allow-mutations` 会消费目标机 `C:\ProgramData\DesktopOps\state\p4b\backup` 下的 B01 备份逐项还原；但不会撤销已写入注册表之外的副作用（比如服务重启）。
- 离线注册表注入：执行前会自动备份 hive 到 `<盘根>\DesktopOpsBackup\<时间戳>`。
- `pe boot register`：`pe boot unregister --allow-mutations` 取消一次性引导并清暂存。
- `pe build`：源 ISO 只读，不需要回滚；不想要了删输出目录即可。
- `unattend` 导出：删对应时间戳目录。
- 镜像缓存：`image cache clean --iso-sha256 <哈希>` 或 `--all --yes`。
- 不能自动回滚的部分（分区、格式化、Apply-Image、BCD 重写）：执行前请先做快照或备份，详见 [failure-recovery.md](failure-recovery.md)。

更完整的失败排查见 [failure-recovery.md](failure-recovery.md)。
