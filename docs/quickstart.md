# 快速上手：从下载到重装完一台电脑

> [!CAUTION]
> ### 镜像需要您自行下载和准备
>
> 您也可以使用本工具进行镜像下载，但**不保证下载速度能跑满带宽**。

> **先说清楚“管理员”**：本文所有“管理员”都指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**。下文简写为“管理员（非终末地）”。

这篇文档写给第一次用 DesktopOps Assistant 的人。不要求你懂命令行，也不要求你懂镜像格式，照着顺序做就行。

## 1. 先确认你的电脑够不够格

| 项 | 要求 | 不满足会怎样 |
|---|---|---|
| 系统 | Windows 10 1809（Build 17763）或更高、Windows 11，64 位 | 安装器会直接拒绝；主程序启动自检也会判失败 |
| 架构 | x64（32 位、ARM64 未支持） | 不支持 |
| 权限 | 管理员（Windows 系统权限，非终末地） | 启动就弹 UAC；不接受就进不去 |
| 硬盘空间 | 缓存盘至少空 2 GB 才能跑，建议 10 GB 以上 | 低于 2 GB 自检失败；2～10 GB 只警告 |
| 网络 | 首次准备可以联网；也可以全程用本地/SMB 离线源 | 没有网卡时 HTTP 源不可用，只警告 |

> 为什么下限是 Windows 10 1809（17763）？界面框架 WinUI 3 / Windows App SDK 支持的最低系统就是 Windows 10 1809，安装器（`MinVersion=10.0.17763`）与程序启动自检都按这个门槛把关，两边一致。

完整的支持矩阵（含固件、分区表、镜像格式、FirPE 版本）见 [support-matrix.md](support-matrix.md)。

## 2. 下载哪个包

打开 [Releases 页面](https://github.com/hupo-wheel/DesktopOps/releases)：

| 文件名 | 类型 | 怎么用 |
|---|---|---|
| `DesktopOps-Setup-win-x64.exe` | 安装版 | 双击，按向导下一步，默认装到 `Program Files\DesktopOps`，开始菜单和桌面有图标，卸载入口叫 `Uninstall DesktopOps` |
| `DesktopOps-Portable-win-x64.zip` | 便携版 | 解压到一个文件夹，双击文件夹根目录的 `DesktopOps.App.exe`，不写安装项 |

两个包的内容一样，只是一个“装进去”，一个“放在那”。安装版需要管理员（Windows 系统权限，非终末地）确认，因为它要往 `Program Files` 写文件。

包里**不含**任何 Windows 镜像、PE 镜像、厂商软件或驱动，这些要你自己准备（合法来源）。镜像需要您自行下载和准备；您也可以使用本工具进行镜像下载，但不保证下载速度能跑满带宽。

## 3. 第一次打开会发生什么

1. 弹出 UAC（用户账户控制），点“是”。主程序清单写死了要管理员权限——这里说的是 **Windows 管理员，不是终末地的那位管理员**。
2. 程序做 9 项启动自检，结果显示在「执行」页，可以随时重跑：

| 检查项 | 通过标准 | 不通过等级 |
|---|---|---|
| 操作系统 | Build ≥ 17763（Windows 10 1809） | 失败 |
| 64 位系统 | 是 | 失败 |
| 管理员权限 | 已提权（这是 Windows 管理员权限，不是终末地的那位管理员） | 失败 |
| DISM 工具 | 系统目录有 `dism.exe` | 失败 |
| .NET 运行时 | 主版本 ≥ 10 | 失败 |
| 缓存磁盘空间 | ≥ 2 GB 通过；2～10 GB 警告；≥ 10 GB 完全通过 | 失败/警告 |
| 缓存目录可写 | `C:\ProgramData\DesktopOps\cache\images` | 失败 |
| 日志目录可写 | `C:\ProgramData\DesktopOps\logs` | 失败 |
| 网络适配器 | 至少 1 个启用 | 仅警告 |

3. 界面左侧分两组：
   - **系统重装**：执行 / 部署向导 / 执行中心
   - **重装后执行**：软件安装 / 系统清理 / 小工具（家目录迁移、主题解锁、MacType、OldNewExplorer、字体修改、成品主题下载）
   - 底部：日志 / 设置
4. 快捷键：`Ctrl+1..8` 切页，`F9` 折叠/展开侧栏，`Ctrl+,` 打开设置，`F10` 主菜单，`Ctrl+?` 快捷键总览，`Ctrl+Q` 退出，`Ctrl+W` 关窗。窗口最小 760×560；宽度小于 900 时侧栏会变成抽屉。

## 4. 数据都存在哪

全部在 `C:\ProgramData\DesktopOps\` 下（如果 ProgramData 不可用会退到 LocalAppData 甚至临时目录）：

| 路径 | 存什么 |
|---|---|
| `logs\desktopops-yyyyMMdd.jsonl` | 结构化日志，界面「日志」页实时同步（最多保留 2000 条） |
| `cache\images\objects\<sha256>\<文件名>` | 镜像缓存，按 SHA256 去重 |
| `cache\software\` | 软件安装时下载的安装包 |
| `software-tools\` | 软件安装使用的便携工具解压目录 |
| `inbox\` | 你自己放进去的本地离线安装包 |
| `python\3.15.3\` | 内置 Python 运行时首次使用时解压的持久目录（系统清理 Python 清理项与小工具共用） |
| `settings.json` | 界面设置（新手/专家模式、外观等），损坏或缺失会回退默认值 |
| `unattend\<时间戳>\` | 导出的 `unattend.xml`、差异文本、生成报告、外置首登脚本 |
| `deploy-plans\` | dry-run 生成的部署计划（每个 `<planId>.json` 一份） |
| `deploy\` | 部署配置包暂存 |
| `pe-builds\` | PE 构建计划与报告（每个 `<planId>` 一个目录） |
| `pe-boot\` | PE 引导注册的状态、计划与报告 |
| `jobs\` | 部署作业（`job.json` 与 `deploy-plan.json`） |
| `credentials\<名字>.bin` | DPAPI 加密的远程凭据（只有用远程命令/测试时才需要） |
| `security\bcd-trust-v1.pub` | 人工模式 BCD 授权信任公钥（72 字节，仅 Administrators + SYSTEM 完全控制；由本机 CNG 密钥生成，不是密码） |
| `security\bcd-trust-auto-v1.pub` | 自动模式 BCD 授权信任公钥（72 字节，自动模式机器密钥生成，与人工信任锚隔离） |

## 5. 一条完整的重装路线

下面按顺序走。每一步都先做“只读/演练”，确认没问题再做下一步。

### 第 1 步：准备并获取镜像

在「部署向导」的「配置镜像源」里选一种来源：

- **本地文件**：填绝对路径，比如 `D:\images\install.wim`（相对路径和 UNC 不支持）。
- **局域网共享**：`\\server\share\install.wim`，用当前 Windows 登录身份访问，不保存共享凭据。
- **HTTP/HTTPS**：填直链，匿名下载，地址里不能带用户名密码。
- **ED2K / 磁力链接（支持多源）**：可直接粘贴同一镜像的多个链接（每行一条，例如 ED2K + 磁力）。工具会按 `manifests/sources/routing.yaml` 策略并发探测各候选源，按“可用性 → 协议优先级 → 源数量/延迟 → 历史吞吐 → 输入顺序”选路；当前源失败或超过无进度切换时间会自动切到下一条，并按失败冷却与历史吞吐持久化选路指标到 `ProgramData\DesktopOps\state\source-routing.json`。单 ED2K 仍优先使用 Aria2 Next（`manifests/ed2k/servers.yaml` 服务器池按源数量探测排序，默认启用 UPnP 争取 High ID，可选 Kad `nodes.dat`）；用 `scripts/fetch-aria2.ps1` 按固定版本与 SHA256 下载到 `assets/aria2`，缺失或启动失败时自动回退内置 ED2K 客户端。磁力链接缺少 Tracker 时会追加 `manifests/bt/trackers.yaml` 公共 Tracker；BT 连接数上限与 CPU 核心数挂钩（每核心 4 条，限制在 8–48 条），分段并行最多 8 路。

本地文件选择 ISO 时会自动只读挂载、定位 `sources\install.wim` 或 `install.esd` 并缓存校验；直接填写本地 ISO 路径，或通过 HTTP/SMB/ED2K/BT 下载 ISO 也受支持（缓存 ISO 后由版本选择、预装应用探测与介质落位自动挂载/卸载）。

SHA256 期望值是可选的（64 位十六进制）；填了就会在完成后核对，不匹配立即失败。同一条镜像只缓存一份，第二次获取直接命中缓存。下载中断后保留断点，下次续传。

没网也能玩：用本地文件或 SMB 共享。

### 第 2 步：选镜像索引

获取完成后进入「选择映像索引」，工具用 DISM 的 `Get-WimInfo` 读出 WIM/ESD 里的索引列表（比如“Windows 10 专业版”“Windows 10 家庭中文版”），点一下你要装的那个。

注意：WIM/ESD 直接读取；ISO 会自动只读挂载并定位其中的 `sources\install.wim`/`install.esd` 后读取索引，读取结束立即卸载；`.swm` 拆分镜像暂不支持。命令行 `DesktopOps.Cli image inspect --iso <文件>` 也提供只读挂载探测。

### 第 3 步：填调谐单（账户 / 设备名 / 加域 / 网络）

- **账户**：用户名留空 = 启用内置 `Administrator`（Windows 自带的超级管理员，非终末地那位）；密码可以留空；可以勾选加入管理员组（Windows 的管理员组，不是终末地的管理员组）。
- **设备名**：最多 15 字符；选“随机名”就不能加域。
- **加域**（默认关）：选离线 djoin 时只出计划和校验，实际要在域环境里人工跑；选在线 `UnattendedJoin` 会提示信任风险。
- **静态网络**（默认关）：填 IP、掩码、网关、MAC（会被规范成 `AA-BB-CC-DD-EE-FF`）；DNS 从 6 个预设里挑：自动获取、阿里云、腾讯云、CNNIC、谷歌、自定义。

### 第 4 步：审阅并导出

第 7 步会显示 `unattend.xml` 的预览、逐节点差异（新增/删除/修改，旧值→新值）和执行计划。密码默认显示成 `******`，需要核对时勾“显示密码明文”。校验不通过不会让你生成。

导出的文件在 `C:\ProgramData\DesktopOps\unattend\<时间戳>\`，导出后权限收紧到仅 Administrators 和 SYSTEM。

> 提醒：Windows 应答文件规范要求密码以明文节点写进 `unattend.xml`，所以导出目录要自己收好；程序生成的预览、差异、报告与日志均已脱敏。

### 第 5 步：先生成部署计划（不动手）

对应命令是 `DesktopOps.Cli deploy --plan --target <目标机> --iso <文件>`。它只读地探测目标机的磁盘（`Get-Disk`/`Get-Partition`/`Get-Volume`）、计算 ISO 哈希、只读挂载探测 ISO，然后写一份本地 JSON 计划，**不会写目标机磁盘，也不会导入缓存**。

计划会告诉你：目标磁盘/分区、ESP 怎么选、主确认串样例、BCD 覆盖授权方式（`signedEnvelopeV1`，后面要靠 CNG 签名信封，不再有固定口令；auto 自动模式静默签发，manual 人工模式弹 CNG 保护窗口）、阻断原因（如果有）。目前方案 R 的规则要点：

- 目标盘必须 GPT，系统 UEFI 启动；磁盘必须在线可写；
- 合法 ESP 只有一个就自动用；0 个阻断；多个要用 `--esp <磁盘>:<分区>` 指定；
- Windows 分区不能低于下限（清单里是 20 GB）；
- 对正在运行的系统盘：规划时只警告，真执行时阻断；
- Windows 分区建议保留恢复分区、MSR 分区，缺了只警告。

### 第 6 步：定制 PE、确认 BCD 授权并注册一次性引导

1. 准备一份合法的 FirPE ISO（当前适配 2.1.1）。
2. 构建：`DesktopOps.Cli pe build --source <PE.iso> --output <输出目录> --allow-mutations`。不带 `--allow-mutations` 时只出计划。源 ISO 只读不改。
3. 准备并授权计划：
   - 用界面向导（推荐）：「部署向导」最终确认并点“开始执行”后，执行中心会自动准备安装环境（校验 FirPE 载体、注入载荷、生成计划），**不会立刻写 BCD**；准备完成后需点击“设置重启后自动安装”并在确认框中确认，才会写入一次性 PE 引导；之后还需点击“立即重启开始安装”并确认才会重启进入 PE。自动模式使用独立自动模式机器密钥 `DesktopOps-BcdApproval-Auto-v1` 静默签发 `BCDSIG-v1` 信封并暂存 `security\bcd-trust-auto-v1.pub`，**无 CNG 弹窗、无需密码**。
   - 用命令行（auto）：`DesktopOps.Cli pe-guided prepare --staging C:\DesktopOpsPE --mode auto ...` 会自动用本机不可导出的自动模式机器密钥签发 `BCDSIG-v1` 信封并暂存 `security\bcd-trust-auto-v1.pub`，**全程不弹 CNG 窗口、无需输入密码**，在 WinRM/服务等非交互会话下也可用；如需外部预签名，再显式传 `--bcd-token <BCDSIG-v1...>`。
   - 用命令行（manual）：先运行 `DesktopOps.Cli deploy bcd-authorize --plan C:\DesktopOpsPE\deploy-plan.json`（弹 CNG 保护窗口并输入密码/允许，打印一张 10 分钟内有效的一次性信封），进 PE 后粘贴。
4. 注册：`DesktopOps.Cli pe boot register --wim <构建出的WIM> --allow-mutations`（如果前一步已通过 App 生成 v2 计划，注意不要让计划里的签名信封过期；过期就重新签发）。默认暂存到 `C:\DesktopOpsPE`，并写入一次性引导序列。想撤销：`pe boot unregister --allow-mutations`。
5. 注册完请**优雅关机**（`shutdown /s /t 0`），不要硬重置。

#### 第 6.5 步（人话版）：BCD 授权信封与两种签名模式

**这是什么 / 为什么要这样**：重装方案会删掉旧 BCD 并重建引导，所以不能再用公开的固定口令“糊弄”过去。程序会让本机 CNG 密钥签一张**一次性授权信封**（`BCDSIG-v1...`）：它把这次计划的哈希、目标磁盘/分区、作业号和 10 分钟有效期都绑在一起，并由 PE 在改 BCD 前验签、记入一次性消费账本。

**正常会发生什么（分两种模式）**：

- `auto` 自动模式（默认，App 向导与 `pe-guided prepare --mode auto` 走这条）：使用独立的自动模式机器密钥 `DesktopOps-BcdApproval-Auto-v1`（`MachineKey`、`Signing`、`ExportPolicy=None`、`UIPolicy=null`）直接签名，信任公钥为 `security\bcd-trust-auto-v1.pub`。**全程不弹 CNG 窗口、不需要输入密码**，在 WinRM/服务等非交互会话下也可用；签发/暂存失败就中止，不写部分授权、不注册引导。
- `manual` 人工模式（手动确认流程，保持 fail-closed）：使用人工机器密钥 `DesktopOps-BcdApproval-v1`，建钥参数带 `ForceHighProtection`。首次在本机建不可导出密钥时，Windows 安全中心会弹出“此应用需要创建加密密钥”，需**设置并确认一个密钥保护密码**并点“确定”；之后每次签发会提示“需要凭据”，**输入该密码并点“允许”**。信任公钥为 `security\bcd-trust-v1.pub`。这个密码由 Windows/CNG 管理，DesktopOps 不保存也不记录；取消/不允许即失败，不降级。

**出错了会怎样**：点取消、无交互桌面（manual 路径）、信封过期、改了计划、换了磁盘/作业、机器不是原来那台（信任公钥/`keyId` 不匹配）或旧口令 `BCD-OVERWRITE-OK` —— 全部会被拦住（退出码 2 / PE Guard），不会执行部署链、不会碰 BCD；账本写失败也会在 D09e/D10 之前停下。

**怎么自己检查**：自动/人工模式的暂存目录分别有 `security\bcd-trust-auto-v1.pub` / `security\bcd-trust-v1.pub`（72 字节，仅管理员/SYSTEM 可写）；`deploy bcd-authorize` 输出计划哈希、`keyId` 和有效期；PE 结束后看 `deploy-result.json` 的 G03/D06（“主确认串与 BCD 签名授权信封均校验通过（keyId=...，有效期至 ...）”）与 `D09d.bcd-approval-consume`（“已写入一次性消费账本”/“同一作业重试：沿用已消费…”）。更完整的安全边界见 [security.md](security.md) 2.2。

### 第 7 步：进 PE 安装

重启后进入 FirPE，钩子脚本在收尾阶段自动调用 `DesktopOps.Cli.exe pe-guided --auto`：

- `manual` 模式：在 PE 里手动输入主确认串 `DEPLOY-R-<磁盘>-<分区>-<卷标或序列号后4位>-<容量GB>`，再粘贴主机端刚签发的 `BCDSIG-v1...` 信封（用 `deploy bcd-authorize` 生成，**10 分钟内有效**），最多 3 次机会；不再有固定口令；
- `auto` 模式：主确认串和签名信封提前固化在计划里（自动模式由独立自动密钥静默签发，人工签发则经 CNG 保护窗口），PE 侧仍要 `--auto` 才算数；只有计划写明 `rebootOnSuccess=true` 才会自动重启；
- `probe` 模式：只演练不写盘、不重启。

装完后的结果写在暂存目录和 `X:\DesktopOps` 的 `deploy-result.json` 里（含 G03/D06 验签与 D09d 账本消费结果）。

### 第 7.5 步：新系统首登自动打开并安装软件

在「部署向导」的「重装后软件」里可以提前勾选要安装的软件（默认勾选运行库等基础项；手动安装、需要本地安装包或交互式安装的条目不会随部署自动执行）：

1. 部署准备时，当前 DesktopOps 自包含程序目录和软件选择快照会复制到非目标分区的 `DesktopOpsMedia`；
2. PE 在重启前把程序复制到新系统的 `C:\Program Files\DesktopOps`，并写入一次性登录任务与快照（`C:\ProgramData\DesktopOps\post-deploy.json`）；
3. 首次登录桌面后约 12 秒，桌面快捷方式对应的 DesktopOps 会自动打开并直接进入「软件安装」页；
4. 页面会列出部署前勾选的软件并弹出**一次确认框**，点“确认并开始安装”后才会批量下载并安装（已安装且最新的会跳过，单项失败继续后续项，不会自动重启）；点“暂不安装”则不做任何安装。

> 说明：首登自动打开依赖系统计划任务，第一个登录账户建议是管理员（内置 Administrator 或加入管理员组的账户）；标准账户可能弹 UAC。该功能不会修改密码、AutoLogon 或登录策略。PE 复制安装的 DesktopOps 不写卸载注册表项，要移除时删除 `C:\Program Files\DesktopOps`、`C:\ProgramData\DesktopOps\post-deploy.json` 和桌面/开始菜单快捷方式即可。

### 第 8 步：装完再调谐（可选）

系统能进桌面后，按需做：

- `DesktopOps.Cli remote configure --target <目标> --dry-run` 先演练在线后配置（baseline 18 步），确认后再 `--allow-mutations`，红线步骤另加 `--approve`；
- 或者用界面里的「软件安装」「系统清理」「小工具」等入口：
  - **软件安装**：进入页面会自动检测本机安装状态与最新版本（注册表卸载项 + Appx/MSIX，运行库等支持显式 `detect` 规则识别非 winget 安装与系统组件）。能拿到版本号的卡片显示“已安装/可更新至 x.y.z”，可逐个点「更新」，也可点顶部「一键更新」在确认后逐个下载并安装（不会自动重启）。首次检测可能受网络影响，可随时点「刷新状态」重试。新通道、分类、选路与卸载接着看这几条：
    1. **装什么、装去哪**：除了 `winget`、直链和 `exe/msi/msix/zip` 安装包，还支持 `command`（`pip install`）、`scoop` 引导安装、`uvTool`（uv 工具）、`userBinZip`（便携 zip 通用通道，当前清单未使用）和 `api`（官方入口动态解析：下载时实时请求官方接口提取最新直链，支持 `{timestamp}` / `{timestamp_ms}` / `{nonce}` / `{md5(...)}` 模板签名，日志不落签名地址）。Scoop 装在 `%USERPROFILE%\scoop`，uv 工具的 shim 放在 `%USERPROFILE%\.local\bin`；两处都写 `HKCU` 用户 PATH（只影响当前 Windows 用户，不是全机系统 PATH），新开终端就能直接敲命令。Qoder / Qoder CN 使用官方 System 系统级安装器（装到 Program Files、所有 Windows 账户可用）；Trae / Trae CN 由管理员静默安装到 64 位 Program Files（官方只发 User 版安装器，卸载登记等仍按当前用户写入，卡片说明有标注）。
    2. **分类按用途、候选箱只能选一个、依赖自动提前**：全清单按“用途/使用场景”分为 P0 运行库 → P1 影音与创作 → P2 办公与 AI → P3 日常桌面应用 → P4 游戏与娱乐 → P5 网络实验（eNSP）→ P6 开发工具；P0 默认全选，P6 开发工具默认不勾选并排在最后。互斥候选用候选箱：听歌二选一、视频剪辑（必剪 / 剪映专业版）二选一、输入法（微信 / 千问 / 豆包）三选一——勾选其一会自动取消另外两项，同一份安装计划同时选多项会被判无效。跨分类依赖（如 `ww-climanager` 依赖 P6 的 Python 与 uv）不需要单独分类，计划会自动把被依赖项排到前面并提示“依赖延后”。
    3. **源不用你手动换，像坐火车自动选线**：程序会对 **Scoop 本体源、Scoop main bucket、pip 索引**这三条线路先试跑测速，国内镜像正常通车时 **CN 优先**挑国内线；**只有全部镜像失败才回退官方源**这条兜底主线。装后程序会幂等写进 Scoop 配置、bucket 源和 pip 源，你不用再手动改配置。这里换的是源仓库/索引线路，Scoop bucket 里的软件安装包本身仍从原来的 GitHub 或官网 CDN 下载。**例外情况**：如果系统里设了环境变量 `PIP_INDEX_URL`，pip 会优先听这个环境变量（相当于更高优先级的调度令），盖过刚写入的 pip 配置；程序会在安装/配源结果里提醒你。
    4. **看到“版本未知”不是坏了**：靠 `detect.filePaths` 认出来的工具（如 Scoop、`ww`），只要对应文件或目录存在就算已安装，但读不到版本号，所以卡片显示**“已安装但版本未知”**，并且**不提供一键更新**。
    5. **卸载怎么下车**：点「卸载」照样先弹确认框。普通软件走 Windows 程序和功能或 Appx 通道；`uv`（pip 装的）弹窗会写明执行 `python -m pip uninstall -y uv`，`ww-climanager` 会写明执行 `uv tool uninstall ww-manager`（注意包名是 `ww-manager`，不是 `ww`），跑完程序会自动复查包还在不在。Scoop 本体没有卡片卸载按钮，避免你一不小心把整列装着 Scoop 应用的火车全清走：想卸某个 Scoop 包在终端跑 `scoop uninstall <包名>`；只有确定连 Scoop 本体连同所有 Scoop 应用一起不要了，才手动跑 `scoop uninstall scoop`（它也会向你再次确认）。清单加载时还会核对安装命令和卸载包名是否一致（装的是 `ww-manager`，卸载就不能写成 `ww`），对不上直接拒绝加载；只靠 `filePaths` 检测到、又没声明自动卸载规则的条目（如 Scoop 本体）不显示卡片卸载按钮，服务层直接调用也只会提示手动卸载，不会误报“未检测到”。
    6. **补全只作用于 pwsh 7**：安装后会向 **pwsh 7 当前用户**的 `Profile.ps1` 写入带标记的受管补全区块（不动你自己的其它内容），并在旁边的 `completions\` 目录生成 `uv` / `pip` / `ww` 补全脚本。**Windows PowerShell 5.1 完全不改动**。如果执行策略是 `Restricted`，程序**只给提示**（如让你执行 `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`），**不会替你修改执行策略**。
  - **系统清理**：进入页面即在后台只读扫描并显示预计空间；默认勾选低/中风险项，高风险项不默认勾选且必须二次确认。清理前会弹出具名清单确认，删除不可恢复。除 Dism++/常用垃圾清理外，还包含 WPS 旧版残留、桌面失效快捷方式、截图目录、内核诊断残留、Prefetch、驱动仓库旧驱动包、被取代的 Appx 旧包与清除此电脑第三方快捷方式等 DesktopOps 自研项（由内置 Python 脚本执行）。
  - **小工具**：家目录迁移、主题解锁（UltraUXThemePatcher）、MacType、OldNewExplorer、字体修改（No!! MeiryoUI 移植）与成品主题下载；全部默认预演，真实执行需确认，第三方主题/字体修改前建议先创建系统还原点。

## 6. 卸载与升级

- **安装版**：从开始菜单的 `Uninstall DesktopOps` 卸载；升级时用新版安装包覆盖安装即可。
- **便携版**：直接删文件夹。
- `C:\ProgramData\DesktopOps\` 下的日志、缓存和设置**不会**被自动删除；想彻底清干净，手动删这个目录（删之前确认里面没有要留的 `unattend` 导出文件）。

## 7. 下一步看什么

| 想做的事 | 看哪篇 |
|---|---|
| 查某个命令的完整参数 | [cli-reference.md](cli-reference.md) |
| 改清单、加一项配置 | [manifests-schema.md](manifests-schema.md) |
| 出错了怎么查 | [failure-recovery.md](failure-recovery.md) |
| 搞清楚权限和确认串规则 | [security.md](security.md) |
