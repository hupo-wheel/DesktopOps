<div align="center">

# DesktopOps Assistant

</div>

> [!CAUTION]
> ### 镜像需要您自行下载和准备
>
> 您也可以使用本工具进行镜像下载，但**不保证下载速度能跑满带宽**。

<div align="center">

**Windows 本地重装全流程运维工具**  
WinUI 3 · .NET 10 · GNOME 骨架 × Material 3 视觉

[![License: MITNC-1.1](https://img.shields.io/badge/License-MITNC--1.1-red.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![WinUI 3](https://img.shields.io/badge/WinUI-3-0078D4)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![Windows 10/11 x64](https://img.shields.io/badge/Windows-10%201809%2B%20%7C%2011%20x64-0078D4?logo=windows&logoColor=white)](docs/support-matrix.md)
[![Release](https://img.shields.io/github/v/release/hupo-wheel/DesktopOps?display_name=tag&label=Release&color=success)](https://github.com/hupo-wheel/DesktopOps/releases)

[下载安装版 / 便携版](https://github.com/hupo-wheel/DesktopOps/releases) · [快速上手](docs/quickstart.md) · [命令行参考](docs/cli-reference.md) · [架构说明](docs/architecture.md) · [失败恢复](docs/failure-recovery.md)

</div>

> **定位**：一款底层 WinUI 3 + GNOME 软件设计规范 + MD3 视觉风格的 Windows 本地重装工具。

> **先对个暗号**：这篇文档里凡是出现“管理员”，说的都是 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**。漂泊者别认错人。

<a id="toc"></a>

## 目录

<details open>
<summary>展开 / 收起章节目录</summary>

- [序章：回到今州城的漂泊者](#prologue)
- [第一章：出发前的体检](#ch1)
- [第二章：这趟潮汐任务要走哪几步](#ch2)
- [第三章：启程前的行囊](#ch3)
- [第四章：数据坞里的镜像](#ch4)
- [第五章：写给未来系统的一封调谐单](#ch5)
- [第六章：先画一张潮汐地图，再走进 PE](#ch6)
- [第七章：潮水退去之后的调谐](#ch7)
  - [小工具二创说明（字体修改模块）](#tools-credit)
- [第八章：鸣潮守则——默认拒绝，不会乱来](#ch8)
- [第九章：同行者的笔记（开发者看这里）](#ch9)
  - [技术栈](#tech-stack)
  - [仓库结构](#repo-structure)
  - [文档地图](#doc-map)
- [第十章：关于 FirPE 与第三方合规（这条请漂泊者认真看！）](#ch10)
- [尾声：愿你的终端常亮](#epilogue)
- [附章：沿途同行的灯火（引用的项目）](#credits)

</details>

---

<a id="prologue"></a>

## 序章：回到今州城的漂泊者

漂泊者又回到了今州城。

终端里的系统已经跑了太久，注册表像被残象啃过的废墟，启动项比无音区还乱。漂泊者盯着那块屏幕看了很久，最后决定：不修了，重来一次。

可重装系统这件事，从来不是一句“格式化”就能解决的。镜像从哪来、配置怎么写、PE 怎么进、装完还要调什么，每一步都像一条没有标点的潮汐任务，走错一个岔口，就得从头再跑一遍。

于是，终端里多了一个新的模块——**DesktopOps Assistant**。它会把重装系统这件事拆成一步一步：先检查电脑环境，再准备系统镜像和安装配置，然后重启进入 PE 自动装好系统，最后顺手把常用设置一并配好。就像跟着一条潮汐任务指引走一遍，不用死记命令，也不用到处翻教程。

> [!IMPORTANT]
> **底线先写在前面**：它只服务**本地这台电脑**（仓库里另有一套面向测试与编排的远程能力，必须显式指定目标才会启用，详见 [docs/architecture.md](docs/architecture.md)），**不是远程控制工具**。所有会改动系统的操作，都会先把计划摆在漂泊者面前、等漂泊者点确认，默认只演练不动手。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch1"></a>

## 第一章：出发前的体检

在把任何东西交给终端之前，漂泊者先做了一次例行自检——像共鸣者上阵前检查声痕那样。

一共 **9 项**，有一项不对，终端会提前把话说清楚：

| 检查项 | 怎么算过 | 不过会怎样 |
|---|---|---|
| 操作系统 | Windows 10 1809（Build 17763）或更高 | 直接失败 |
| 64 位系统 | 系统是 64 位 | 直接失败 |
| 管理员权限（Windows 系统权限，非终末地） | 当前进程已提权 | 直接失败（主程序清单也写死了要管理员（Windows 管理员，不是终末地那位）） |
| DISM 工具 | 系统目录里有 `dism.exe` | 直接失败，读不了镜像索引 |
| .NET 运行时 | 主版本 ≥ 10 | 直接失败 |
| 缓存磁盘空间 | 可用 ≥ 2 GB 才能跑，≥ 10 GB 才安心 | 低于 2 GB 失败；2～10 GB 只警告 |
| 缓存目录可写 | `C:\ProgramData\DesktopOps\cache\images` 可写 | 直接失败 |
| 日志目录可写 | `C:\ProgramData\DesktopOps\logs` 可写 | 直接失败 |
| 网络适配器 | 至少一个启用中的网卡 | 只警告：本地/SMB 离线源仍可用，HTTP 源不可用 |

体检只是提醒，不是审判——前六项真过不去，后面就别勉强了；网络那条不过，离线装也照样能走。

> [!NOTE]
> **终端记录**  
> 体检结果会实时写进日志：`C:\ProgramData\DesktopOps\logs\desktopops-yyyyMMdd.jsonl`。界面「日志」页同步显示（最多保留 2000 条，自动滚动可关）。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch2"></a>

## 第二章：这趟潮汐任务要走哪几步

漂泊者把整个流程摊在终端上，一共八件事：

1. **先体检**：就是上一章那 9 项，有问题提前说。
2. **准备镜像**：从本地文件夹、局域网共享（SMB）或 HTTP/HTTPS 网址获取 Windows 安装镜像；也支持粘贴 ED2K 链接或 BitTorrent 磁力链接，自动多线程分段下载（最多 8 路并行，按 CPU 核心数自适应）。自动核对 SHA256、支持断点续传；同一个镜像只缓存一份——像数据坞一样，同一条数据不重复收录。
3. **做配置**：在界面里填账户、电脑名、要不要加域、固定 IP、DNS 预设等，自动生成 `unattend.xml`（Windows 装系统时会自动读取的配置单），还能逐条对比改了啥。
4. **先出计划（dry-run）**：真正动手前，先生成一份“部署计划”给漂泊者审核，只写计划文件，不碰磁盘。
5. **进 PE 安装**：通过定制的 [FirPE](https://github.com/FirPE-Team) 引导，重启进入 PE 后按计划装系统；确认串对不上就不干活，避免手滑。
6. **装完再优化**：安全基线、隐私遥测、开始菜单布局、电源、Windows Update 策略、软件/驱动/OEM 信息等一大堆配置项，全部由 `manifests/` 下的清单驱动，可以反复执行，每项都有回滚说明。
7. **PE 定制**：用漂泊者自己合法获取的 FirPE 镜像做钩子注入，生成能让 DesktopOps 自动运行的 PE WIM。
8. **重装后执行与优化目录工具**：软件安装（本机检测、版本对比、单个更新/一键更新、卸载）、系统清理（Dism++ / 常用垃圾清理 / DesktopOps 自研 Python 清理项）、小工具（家目录迁移、主题解锁、MacType、OldNewExplorer、字体修改、成品主题），以及优化目录工具的导入/校验/审计。

（有些词看不懂没关系，接着往下看；想了解细节，文末有整套文档的入口。）

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch3"></a>

## 第三章：启程前的行囊

不用装 .NET，也不用装 Visual Studio。打开 [Releases 页面](https://github.com/hupo-wheel/DesktopOps/releases)，挑一个下载就行：

| 下载这个 | 适合谁 | 说明 |
|---|---|---|
| `DesktopOps-Setup-win-x64.exe` | 大多数人 | **安装版**：按提示下一步，装到 `Program Files\DesktopOps`，开始菜单和桌面都有图标，也带正常的卸载入口（`Uninstall DesktopOps`） |
| `DesktopOps-Portable-win-x64.zip` | 不想安装的人 | **便携版**：解压到一个文件夹，双击根目录里的主启动程序 `DesktopOps.App.exe` 就能用，不写安装项 |

**用之前请确认：**

- 系统是 **Windows 10 1809（17763）或更高 / Windows 11 的 64 位版本**（32 位不支持）。
- 启动时会弹管理员权限确认——这里说的是 **Windows 系统管理员权限，不是终末地的那位管理员**，点“是”就行；界面和命令行命令都需要这个管理员（非终末地）权限来检查和管理系统设置。
- 工具里**不包含任何 Windows 镜像、PE 镜像、厂商软件或驱动**，这些需要漂泊者自己准备（请使用合法来源）。
- **镜像需要您自行下载和准备**；您也可以使用本工具进行镜像下载，但**不保证下载速度能跑满带宽**。
- 数据默认都放在 `C:\ProgramData\DesktopOps\`：日志在 `logs\`，镜像缓存在 `cache\images\`，设置是 `settings.json`，导出的应答文件在 `unattend\`，部署计划在 `deploy-plans\`，PE 工件在 `pe-builds\` 和 `pe-boot\`。

更细的上手步骤见 [docs/quickstart.md](docs/quickstart.md)，支持范围见 [docs/support-matrix.md](docs/support-matrix.md)。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch4"></a>

## 第四章：数据坞里的镜像

漂泊者打开“获取镜像”，终端给了四条路：

- **本地文件**：填绝对路径（比如 `D:\images\install.wim`）；相对路径和 UNC 会被拒绝。
- **局域网共享**：`\\server\share\...`，用当前 Windows 身份访问，不保存共享凭据。
- **HTTP/HTTPS 网址**：匿名下载，地址里不允许带用户名密码；支持 `Range` 断点续传。
- **ED2K / BitTorrent**：粘贴链接或指向 `.torrent`，走 P2P 分段下载；ED2K 服务器清单在 `manifests/ed2k/servers.yaml`，可以自行增删。

几条规矩，漂泊者记在心里：

- **哈希**：SHA256 期望值可以自己填（64 位十六进制）；不匹配就立即失败，绝不覆盖已有对象。
- **断点续传**：HTTP 用 `Range`/`If-Range`；本地和 SMB 按文件长度与修改时间判断；取消后断点保留。
- **去重**：同一个 SHA256 只存一份，存放在 `C:\ProgramData\DesktopOps\cache\images\objects\<sha256>\<文件名>`，再获取就复用缓存。
- **索引**：镜像向导读取缓存镜像的索引；WIM/ESD 直接读取，ISO 会只读挂载定位 `sources\install.wim`/`install.esd` 后读取索引并在 `finally` 卸载（预装应用探测同样支持 ISO），`.swm` 拆分镜像仍明确提示暂不支持；命令行 `image inspect --iso <文件>` 也会只读挂载探测并复查无残留。

> [!TIP]
> **终端记录**  
> 缓存查看与清理：`DesktopOps.Cli image cache list`、`DesktopOps.Cli image cache clean --iso-sha256 <64位哈希>`（或 `--all --yes`）。详见 [docs/cli-reference.md](docs/cli-reference.md)。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch5"></a>

## 第五章：写给未来系统的一封调谐单

镜像就位后，漂泊者在向导里一步步填写这封“调谐单”（`unattend.xml`）：

- **账户**：用户名不超过 20 字符，过滤一批非法符号；留空就启用内置 `Administrator`（Windows 自带的那个超级管理员，**不是终末地的那位管理员**）；密码允许为空；可以勾选加入管理员组（同样是 Windows 管理员组，不是终末地的管理员组）。
- **设备名**：最多 15 字符；选“随机名”时不能同时加域，校验器会直接拦下。
- **加域**（默认跳过）：离线 djoin（默认，只生成计划和校验，实际 `djoin` 要运维在域环境里执行）或在线 `UnattendedJoin`；开启后会提示信任关系风险。
- **静态网络**（默认跳过）：静态 IPv4，MAC 会规范成 `AA-BB-CC-DD-EE-FF`；DNS 预设 6 项——自动获取（DHCP）、阿里云、腾讯云、CNNIC、谷歌、自定义，清单在 `manifests/dns-presets.json`。
- **审阅与导出**：生成 `windowsPE` / `specialize` / `oobeSystem` 三阶段答案文件，逐节点对比“新增 / 删除 / 修改（旧值 → 新值）”；预览默认把密码遮成 `******`，勾“显示密码明文”才还原。校验不过就不会生成。

导出的东西在 `C:\ProgramData\DesktopOps\unattend\<yyyyMMdd-HHmmss>\`：`unattend.xml`、`preview.diff.txt`、`generation-report.json`（`secretsRedacted=true`，不含任何密码）、以及超长首登命令自动外置出来的 `scripts\`；导出后目录权限会收紧到仅 Administrators 和 SYSTEM（这两个都是 Windows 系统里的账户，和终末地无关）。

> [!WARNING]
> **终端记录**  
> Windows 的应答文件规范本身要求密码以明文节点出现在 `unattend.xml` 中，所以这个文件要收好；预览、差异、报告和日志都会脱敏。离线注册表注入走 `manifests/registry/*.json`，默认只干跑，真实写入前会先备份 hive 到 `<盘根>\DesktopOpsBackup\<时间戳>`。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch6"></a>

## 第六章：先画一张潮汐地图，再走进 PE

真正动手之前，漂泊者先让终端画了一张地图——**部署计划**（dry-run）。它只写一个计划文件，不碰磁盘。

**方案 R** 是当前跑通的保留布局重装方案：保留原有 ESP（EFI 系统分区）、MSR、恢复分区，只重装 Windows 分区。这套方案有一套管门规则（完整表格见 [docs/security.md](docs/security.md)）：

- 目标磁盘必须是 GPT，系统必须 UEFI 启动；
- 合法 ESP 恰好一个才自动采用，0 个阻断，多个必须漂泊者自己用 `--esp <磁盘>:<分区>` 指定；
- Windows 分区不得小于清单下限（清单里是 20 GB，实际建议按需分配）；
- 对当前运行中的系统盘，规划态只警告，执行态（PE 里）直接阻断；
- 非管理员运行时直接阻断，退出码 2——此处的管理员依然是 **Windows 管理员，不是终末地那位**。

走到执行那一步，终端要两把“共鸣密钥”：

- **主确认串**：`DEPLOY-R-<磁盘>-<分区>-<卷标或序列号后4位>-<容量GB>`，例如 `DEPLOY-R-0-3-WINDOWS-63`。卷标清洗后只能用字母、数字、点、下划线和中文，长度 1–32；卷标为空或不合法时回退成 `WINDOWS`；容量按 GB 向下取整；输入必须完全一致（区分大小写）。
- **BCD 签名授权信封（`BCDSIG-v1...`）**：旧固定口令 `BCD-OVERWRITE-OK` 已废弃。`auto` 计划使用独立自动模式机器密钥（`DesktopOps-BcdApproval-Auto-v1`，不可导出、无 UI 策略）静默签发一张 ≤10 分钟有效的一次性信封并暂存自动信任锚 `security\bcd-trust-auto-v1.pub`，`pe-guided prepare --mode auto`、App 自动准备/注册与 `deploy bcd-authorize` 自动路径在非交互会话也无 CNG 弹窗、无需密码；`manual` 计划与手动签发仍使用人工机器密钥 `DesktopOps-BcdApproval-v1`（`ForceHighProtection` 保护窗口）并 fail-closed。信封绑定计划哈希/目标磁盘分区/作业号，PE 验签通过并在改 BCD 前记入一次性消费账本；旧口令、过期、篡改、换盘、换作业、重放都会被拒绝。详见 [docs/security.md](docs/security.md) 2.2。

**PE 的那条线**是这样的：

1. 程序**不自带 PE**，漂泊者需要自己准备一份合法的 **FirPE ISO**（当前清单适配 FirPE 2.1.1，靠结构识别而不是版本号）。
2. `DesktopOps.Cli pe build --source <PE.iso> --output <目录>`：默认只生成构建计划（写到 `C:\ProgramData\DesktopOps\pe-builds`）；加 `--allow-mutations` 才会真正提取 WIM 副本、注入钩子脚本（`manifests/pe/assets/onBootFinished.cmd`）和载荷。**源 ISO 只读，不会被改。**
3. `DesktopOps.Cli pe boot register --wim <WIM> --allow-mutations`：把 PE 暂存到系统盘（默认 `C:\DesktopOpsPE`）并注册一次性引导序列。注册后请**优雅关机再开机**，别硬重置，免得丢 BCD 事务日志。这个工具不会自动重启电脑。（界面「部署向导」在执行中心再次确认写入 BCD 后才注册引导；自动模式静默签发信封，人工模式仍弹 CNG 保护窗口，失败都不会写部分授权或注册引导。）
4. 进入 PE 后，FirPE 的 `pecmd.ini` 钩子会在收尾阶段调用 `DesktopOps.Cli.exe pe-guided --auto`，按计划装系统：分区、应用镜像、`bcdboot` 写引导、应用 `unattend.xml`。三种模式任选：`manual`（PE 里手动敲主确认串并粘贴主机端 CNG 签发的 `BCDSIG-v1...` 信封，最多 3 次）、`auto`（主确认串与签名信封已固化进计划，PE 侧还要 `--auto` 双保险，PE 启动时会完整验签信封）、`probe`（只演练，零变更不重启）。只有 `auto` 且计划里 `rebootOnSuccess=true` 才会自动重启。
5. 一句话分工：**FirPE 负责把 PE 跑起来，DesktopOps 负责在 PE 里把系统装好。**

> [!TIP]
> **终端记录**  
> 主机端准备计划：`DesktopOps.Cli pe-guided prepare --staging <暂存目录> --disk <磁盘号> --windows-partition <分区号> --capacity-gb <容量> --index <索引> --mode manual|auto|probe`。更多参数、v2 计划与授权哈希见 [docs/cli-reference.md](docs/cli-reference.md) 与 [docs/pe-firpe.md](docs/pe-firpe.md)。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch7"></a>

## 第七章：潮水退去之后的调谐

系统装好了，事情还没完。漂泊者接着做“重装后执行”，这些能力都在 `DesktopOps.Cli` 与界面里，清单驱动、可重复执行、每项都有回滚说明：

- **在线后配置（P4-B）**：`remote configure --profile baseline|full|rollback`。baseline 共 18 步：审计快照 → 备份 → 安全基线（secedit）→ 区域语言 → 时区 → NTP → 隐私遥测 → 开始菜单与默认关联 → 电源 → Windows Update 策略 → OEM 清点 → 复核/差异/报告/归档；full 追加软件、驱动、可选功能与 OEM 卸载（红线项默认跳过，需逐条 `--approve`）。rollback 共 9 步，消费 B01 备份还原。备份原点在目标机的 `C:\ProgramData\DesktopOps\state\p4b\backup`。
- **系统清理/去臃肿**：`remote debloat`，三个阶段 `debloat-appx-NN → debloat-optimize → debloat-defender`。注意：真实执行会把 Microsoft Defender 通过策略停用（不删文件），重启后生效。
- **驱动迁移**：`drivers probe / backup / prepare / wu-search / check-update / fetch`，导出旧机驱动、排除虚拟设备与远程控制虚拟显示，屏蔽 AMD 显卡驱动的自动更新；`check-update` 只读比对官方更新源，`fetch` 按清单决策下载新版或回退备份、写入决策报告并把音频伴侣组件延后首登。厂商更新源由 `manifests/drivers/vendor-sources.yaml` 驱动（当前启用 Microsoft Update Catalog，无 SHA-256 的驱动包不下载），`fetch` 默认 dry-run，真实下载需显式 `--allow-vendor-download --allow-mutations`。
- **优化目录工具**：`optimize import-dismpp`（把 Dism++ 导出的优化数据转成 yaml 清单）、`optimize check`（校验清单）、`optimize audit`（按 Win7/8/8.1/10/11 审计重名与冲突）。
- **软件安装**：界面「软件安装」按用途分类的 P0–P6 阶段列出 `manifests/software/catalog.yaml` 里的软件（P0 运行库、P1 影音与创作、P2 办公与 AI、P3 日常桌面应用、P4 游戏与娱乐、P5 网络实验（eNSP）、P6 开发工具；P0 默认全选，P6 开发工具全部默认不勾选并排在最后），先自动下载、再由漂泊者点卡片上的“安装”逐个执行。部署前还可以在向导的「重装后软件」里勾选清单：部署完成后 DesktopOps 会复制到新系统，首次登录桌面时自动打开并跳到「软件安装」页，**仍需手动确认一次**后才批量下载安装（已安装的跳过、失败继续后续项、不自动重启）。工具箱里除了 GitHub Release、winget 和直链这几条老线路，还接入了新的站台：
  - **通道与落点**：支持 `exe/msi/msix/zip` 安装包、`winget`、直链、`command`（走 `pip install`）、`scoop` 引导安装、`uvTool`（uv 工具）、`userBinZip`（便携 zip 解压的通用通道，当前清单还没有声明该类型的条目）以及 `api`（官方入口动态解析，见下一条）。Scoop 这座总站建在 `%USERPROFILE%\scoop`，PATH 写进 `HKCU`；uv 工具的小站台（shim）停在 `%USERPROFILE%\.local\bin`，同样写进 `HKCU` 用户 PATH。记进的是当前用户的 PATH 小本本，不是全机共享的系统 PATH，新开终端就能直接敲命令。**Qoder / Qoder CN 与 Trae / Trae CN 按全局/系统级落位**：Qoder 两个版本改用官方 X64 (System) 安装器（`-system.exe`，装到 Program Files、所有 Windows 账户可用）；Trae 官方只发 User 版安装器且不接受 `/ALLUSERS`，由管理员静默安装并用 `/DIR="expand:{commonpf}\Trae( CN)"` 把程序本体装进 64 位 Program Files（卸载登记/快捷方式/用户配置与官方自动更新可能仍按当前用户写入，卡片说明已如实标注）。两者安装都要求管理员权限，`trae` / `trae-cn` 因此可参与部署后自动安装，其余走 `manualDownload` 的启动器与加速器仍由用户点“安装”后弹出官方安装向导。
  - **官方入口动态解析（`download.type: api`）**：像网易 UU / 奇游 / 海豚加速器、少女前线2：追放、必剪、豆包、WorkBuddy、Trae / Trae CN、千问输入法、豆包输入法、蓝色星原：旅谣启动器、向日葵远程控制这类官方直链带时效签名或由接口下发的条目，下载时会实时请求官方入口（GET/POST，可配附加请求头与 `{timestamp}` / `{timestamp_ms}` / `{nonce}` / `{md5(...)}` 模板签名，URL 与请求头值共用同一组时间戳/nonce），用正则从响应里提取最新 HTTPS 直链，再交给同一套选路、缓存与分段下载。入口 20 秒超时、响应体上限 4MB；首轮候选全失败（例如 `auth_key` 约 60 秒过期）会自动重新解析并重试一次；日志只记录入口与目标的 host，不落带 `auth_key` 的完整签名地址。站点差异都写在 `catalog.yaml` 里，不在代码里写死。
  - **分类按用途、依赖定先后、候选箱互斥**：分类只看“用户想让电脑做什么”（阶段＝一级分类、`group`＝二级分类，`category` 与阶段名一致），不再按开源/商业或必选/可选分桶。互斥候选用 `selectionGroup` 表达：听歌二选一、视频剪辑必剪 / 剪映专业版二选一、输入法微信 / 千问 / 豆包三选一（勾选其一自动取消另两项，同一份安装计划只能包含其中一项）。执行顺序由计划器按“阶段 + order + 依赖先行拓扑排序”生成：`ww-climanager` 归在 P4 二游工具但依赖 P6 的 Python / uv，计划会自动把被依赖项提前并提示“依赖延后”，分类与排序互不绑架。清单里还包括 WebView2 Runtime、必剪 / 剪映、豆包 AI / WorkBuddy / Qoder / Qoder CN / Trae / Trae CN / DeepSeek Harness、千问 / 豆包输入法、白银之城 / 星塔旅人 / 蓝色星原：旅谣启动器，Wuwa Tappo 跟进到 1.0.7，尘白禁区与白荆回廊已移除。P3 `远程控制` 分组提供 TeamViewer（`exe /S` 静默）、向日葵与网易UU远程（`manualDownload` 下载后向导安装，UU 远程官方为用户级安装）三个候选，默认不勾选且**不互斥**（可共存；与 P6 SSH 类 `远程连接` 区分；这里只是给目标机装远控软件，不改变 DesktopOps 自身“不是远程控制工具”的定位）。
  - **源选路像坐火车**：Scoop 本体源、Scoop main bucket、pip 索引这三条铁路线，程序会在安装或装后配源前先试跑测速（看首包延迟和吞吐）。国内镜像能正常通车时 **CN 优先**，优先挂国内支线；**仅全部镜像失败才回退官方源**这条兜底主线。装后程序会幂等写好 `scoop config`、bucket 源和 pip 源，重复跑也不会把时刻表越叠越长。注意这里铺的是源仓库/索引的轨道，bucket 里的具体软件安装包（货）仍从原厂仓库（GitHub / 官网 CDN）发货。还有一条高优先级调度令：若系统已设环境变量 `PIP_INDEX_URL`，pip 会优先听它的，盖过刚写入的 `global.index-url`；程序检测到后会在结果消息里提醒。
  - **检测、更新与卸载**：页面会并行检测本机安装状态与最新版本：本机条目读取注册表 Uninstall 与 Appx/MSIX，显式 `detect` 规则可识别非 winget 安装的运行库与系统组件；最新版本来自 GitHub Release、winget 或直链，探测对 GitHub 直连与镜像并发竞速并缓存 20 分钟。像 Scoop、`ww` 这类靠 `detect.filePaths` 认到文件在就算已安装的工具，因为读不到版本号，卡片显示**“已安装但版本未知”**，**不提供一键更新**，不是检测失灵。能拿到版本号的卡片支持单个更新、确认后逐个下载安装的**一键更新**（不会自动重启）。**卸载**同样先弹二次确认：常规条目走 Windows 程序和功能或 Appx 通道；`uv` 与 `ww-climanager` 这类声明了卸载规则的条目，弹窗会直接亮出要执行的 `python -m pip uninstall -y uv` 或 `uv tool uninstall ww-manager`，执行后再复核包有没有清走（若检测到注册表里的其它渠道安装记录，则优先走系统卸载）。**Scoop 本体不开放卡片自动卸载**——手动执行 `scoop uninstall scoop` 会连带卸掉所有 Scoop 安装的应用；只想卸某个 Scoop 包用 `scoop uninstall <包名>` 即可。清单加载时还会像检票口一样核对安装命令与 `uninstall.packageName` 是否一致（比如装的是 `ww-manager`，卸载就不能写成 `ww`），对不上直接拒绝加载；只靠 `detect.filePaths` 认出又没有自动卸载规则的条目（典型就是 Scoop 本体），卡片不显示卸载按钮，即使从服务层直接调用也只回一句“仅支持手动卸载，请按卡片说明执行”，不会含糊地说“未检测到”。
  - **pwsh 补全只调 pwsh 7 的广播**：装完相关条目后，程序只会往 **pwsh 7 当前用户**的 `Profile.ps1` 写一个带起止标记的受管区块（区块外的用户内容不动），并在旁边的 `completions\` 目录生成 `uv`、`pip`、`ww` 的补全脚本供启动时加载。**Windows PowerShell 5.1 一概不碰**；遇到执行策略为 `Restricted`，程序只在提示里请你自己执行 `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`，**绝不替你改策略**——提示单贴在屏幕上，按确认键得靠漂泊者自己。
- **垃圾清理（系统清理）**：界面「系统清理」与 `cleanup scan / run`，清单在 `manifests/cleanup/`，包含 Dism++ 空间回收、常用垃圾清理与 DesktopOps 自研 Python 清理项（WPS 旧版残留、桌面失效快捷方式、截图目录 PrtScn/Win+Shift+S、内核诊断残留、Prefetch 预读缓存、驱动仓库旧驱动包、被取代的 Appx/MSIX 旧包、清除此电脑第三方快捷方式等）。进入页面即后台只读扫描并显示预计空间；默认勾选低/中风险项，高风险项不默认勾选且必须二次确认；执行前始终二次确认，删除不可恢复。自研清理项由随包内置 Python 脚本 `manifests/cleanup/scripts/cleanup_ops.py` 执行，脚本内通过受控子进程调用 `pnputil`/PowerShell 并捕获退出码与输出；路径或清单校验失败时 fail-closed。
- **小工具（重装后执行）**：界面「小工具」与 `tools list / run`，清单在 `manifests/tools/catalog.yaml`，全部条目驱动自清单、支持只读预演（界面「预演」/ CLI 默认 dry-run）、需二次确认的工具会弹窗确认。当前包含：
  - **内置 Python 运行时**：主程序随包分发官方 embeddable Python 3.15.3（`assets/python/python_embed_3153.zip`，约 13.7 MB），首次使用时解压到 `C:\ProgramData\DesktopOps\python\3.15.3`，之后仅经 `IProcessRunner` 调用 `python.exe`（子进程隔离、有退出码/超时/日志）。它同时服务系统清理的 `pythonScript` 操作（`manifests/cleanup/scripts/cleanup_ops.py`）与小工具的 `kind: python` 条目（`manifests/tools/scripts/`）；当前小工具清单尚未声明 Python 条目，接口为后续扩展保留。未找到内置运行时或压缩包时相关清理/工具项明确失败（fail-closed），不会悄悄跳过。
  - **转移当前用户家目录**：将家目录迁移到其他磁盘，支持三种方式——①在线迁移常用文件夹（桌面/文档/下载/图片/音乐/视频）到目标目录并更新 `User Shell Folders`；②离线完整迁移用户配置文件并更新 `ProfileList\ProfileImagePath`（需在 WinPE 或其他管理员账户下执行，不能在线迁移当前正在使用的配置文件）；③恢复上次迁移的注册表路径。复制经 robocopy、注册表写入经 reg.exe，先备份并校验再改路径，原文件默认保留，目标目录与当前家目录/系统目录重叠会被拒绝。
  - **主题解锁（UltraUXThemePatcher）**：不移植该软件，仅从作者官网下载固定版本 4.6.1 并校验 SHA256；下载后自动启动安装向导（请一直点“下一步”，协议页选择“我同意此许可协议”）。安装结束后自动用 WinVerifyTrust 探测 `uxtheme.dll / themeui.dll / uxinit.dll` 是否已变为 patched 并提示重启生效。
  - **MacType 字体渲染**：开源（GPL-3.0）但需 hook 系统渲染，不移植；直接下载官方安装包 `v1.2025.6.9`，复用软件下载的 BGP 风格选路（首包延迟 0.6 + 吞吐 0.4 加权、GitHub 直连/gh-proxy/ghfast/ghproxy.net 镜像）并校验官方 Release 摘要，安装后自动探测是否已安装。
  - **OldNewExplorer**：闭源免费软件，不移植、不代下，点击直接跳转到官方下载页，并自动检测是否已安装。
  - **字体修改（No!! MeiryoUI 移植）**：见下方“二创说明”。支持统一设置标题栏/图标/调色板/状态栏/消息框/菜单字体、执行前自动备份原始字体并一键恢复；**与 MacType 冲突**，检测到 MacType 已安装时自动阻止执行。
  - **成品美化主题下载**：直接跳转到致美化 `zhutix.com`，不内置、不托管任何主题包。
- **发行体积治理**：最终发行包控制在 150 MB 以内：仅引用 WinUI 实际需要的 Windows App SDK 组件（排除未使用的 AI/ML/Search/Widgets，去掉 `onnxruntime.dll`、`DirectML.dll` 等），PE 单文件载荷启用压缩；字体只保留界面实际引用的 `JetBrainsMonoNerdFont-Regular/SemiBold/Bold` 与 `ARFangXinShuH7GBK-HV`、`Blueaka`，**界面已用字体全部保留**，不靠阉割功能或破坏 UI 设计压缩体积。
- **外观**：GNOME 外壳 × Material 3 调色。默认从当前壁纸取色（纯灰等取不到合格颜色时回退到系统强调色，再回退默认蓝 `#00639B`）；「设置」页可切 9 种调色方案、4 档对比度，也能改用系统强调色或自定义种子色。

> [!WARNING]
> **终端记录**  
> 所有带 `--allow-mutations` 的命令都要先跑一遍 `--dry-run`；红线步骤（B11/B71/B72/B80/B85/B86/B89）真实执行前要逐条 `--approve`。诊断和恢复见 [docs/failure-recovery.md](docs/failure-recovery.md)。

<a id="tools-credit"></a>

### 小工具二创说明（字体修改模块）

「字体修改（No!! MeiryoUI 移植）」模块是**基于 GitHub 项目 [Tatsu-syo/noMeiryoUI](https://github.com/Tatsu-syo/noMeiryoUI) 的二创移植**：

- 上游项目：`Tatsu-syo/noMeiryoUI`（版权归 Tatsu-syo 及贡献者所有），许可证 **MIT**；参考版本为 `TAG-3.5.2.1`（noMeiryoUI 3.5.2.1）。
- 移植范围：仅移植“读取/设置 Windows 系统界面字体”的核心能力（对应上游 `program/noMeiryoUI.cpp` 的 `setFont` / `setFontAdjusted` 与 `NONCLIENTMETRICS` / 图标标题 `LOGFONT` 逻辑）：通过 `SystemParametersInfo(SPI_SETNONCLIENTMETRICS / SPI_SETICONTITLELOGFONT)` 修改标题栏、图标、调色板标题、状态栏/提示、消息框、菜单六类字体，并像上游一样调整标题高度与 Windows 11 内边距。
- 本项目改动：以 C# + WinUI 3 重新实现（不再分发原 MFC/Win32 可执行文件）；新增执行前一次性原始字体备份（`C:\ProgramData\DesktopOps\tools\font-changer-backup.json`）与“恢复备份”；新增 MacType 冲突检测（检测到 MacType 时禁止执行）；接入小工具清单、dry-run、二次确认与日志。
- 依据 MIT 许可，上游版权与许可声明随本说明保留；上游的商标、名称仅用于说明来源与致谢。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch8"></a>

## 第八章：鸣潮守则——默认拒绝，不会乱来

- 所有系统命令（DISM、pnputil、reg、secedit、bcdedit 等）以及内置 Python 运行时都走统一子进程出口 `IProcessRunner`：有日志、有退出码（CLI 约定 `0` 成功、`1` 执行失败、`2` 参数或环境错误），能测试也能追溯；清理脚本内部的 `pnputil`/PowerShell 也通过捕获输出与退出码并汇总为 JSON 结果。
- **改系统默认是关着的**：命令行的 `--dry-run` 和 `--allow-mutations` 必须二选一（不能都不写，也不能同时写）；界面里对应“允许修改”开关的二次确认；涉及红线的步骤还要逐条 `--approve`，没批准的步骤直接跳过、不发起任何远程调用。
- 部署计划主确认串与 `BCD-OVERWRITE-OK` 严格分离——两把“共鸣密钥”，PE 里对不上就拒绝执行（manual 模式最多给 3 次输入机会）。
- 每个步骤都能重复执行、能重入，并配有回滚说明。断点续跑靠 journal：强杀进程后重跑会自动跳过已完成的步骤，加 `--force` 才清掉重来。
- 密码、域凭据用 Windows DPAPI（CurrentUser 作用域）加密存在 `C:\ProgramData\DesktopOps\credentials\<名字>.bin`，用 `scripts\vm-credential.ps1 -Name vm` 登记；明文只在本地子进程里解密，不进仓库、不进日志和报告。日志与报告自动脱敏。
- 主程序启动就要求管理员权限（写死在程序清单里）——再次强调，这是 **Windows 管理员（不是终末地的那位管理员）**。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch9"></a>

## 第九章：同行者的笔记（开发者看这里）

环境：.NET 10 SDK（VS 2026 也可以）。不想手动装环境的话，运行仓库里的引导脚本：

```powershell
# 1. 环境引导：自动安装 .NET 10 SDK、开发人员模式等（断网用 -Offline）
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1

# 2. 编译 + 跑测试
dotnet build DesktopOps.sln
dotnet test DesktopOps.sln

# 3. 启动界面（需要管理员权限——Windows 管理员，不是终末地那位）
src\DesktopOps.App\bin\Debug\net10.0-windows10.0.22621.0\win-x64\DesktopOps.App.exe
```

- 打安装包 / 便携包：`powershell -ExecutionPolicy Bypass -File .\scripts\package.ps1`（需要 7-Zip 和 Inno Setup 6 或 7，产物输出到 `artifacts\dist\`：`DesktopOps-Portable-win-x64.zip` 与 `DesktopOps-Setup-win-x64.exe`）。App 以自包含方式发布，纯净系统无需预装 .NET 运行时；发布流程与 Tag 命名见 [docs/contributing.md](docs/contributing.md)。
- 引导脚本全部参数、退出码与离线包准备：见 [docs/contributing.md](docs/contributing.md) 和 [README-ENVIRONMENT.md](README-ENVIRONMENT.md)。
- 测试报告生成：`powershell -File scripts\test-report.ps1`，报告写到 `docs\testing\`。

<a id="tech-stack"></a>

### 技术栈

| 项 | 版本 |
|---|---|
| 语言 / 框架 | C# 14 / .NET 10（`net10.0-windows10.0.22621.0`） |
| 界面 | WinUI 3 + Windows App SDK 2.7.0（主界面只认 WinUI 3，不用 WPF/WinForms/WebView2） |
| MVVM | CommunityToolkit.Mvvm 8.4.1 |
| 清单 | 以 YAML 为主（YamlDotNet 16.3.0），少量 JSON 数据文件（如 `dns-presets.json`、`registry/default.json`）；策略、软件、驱动、OEM 等全部由 `manifests/` 驱动 |
| 测试 | xUnit 2.9.3 + FluentAssertions 7.2.0 + Moq 4.18.4 |

界面风格为 **GNOME 骨架 × Material 3（MD3）配色**：外壳、导航分组、设置结构与快捷键按 GNOME 规范组织，按钮、卡片、颜色与调色保留 MD3 视觉层（壁纸取色 + 系统强调色回退，默认蓝 `#00639B`），全部用 WinUI 3 原生资源字典与模板实现；设计裁决、资源体系、动效规范与守卫测试见 [docs/design-system.md](docs/design-system.md)。

<a id="repo-structure"></a>

### 仓库结构

```text
src/
  DesktopOps.App            WinUI 3 交互界面
  DesktopOps.Core           领域模型与编排
  DesktopOps.Infrastructure 系统调用（进程 / DISM / 注册表 / WinRM / PE 构建）
  DesktopOps.Plugins        provider 扩展（当前为占位工程）
  DesktopOps.Agent          代理进程（当前为 Phase 0 骨架）
  DesktopOps.Cli            命令行（remote / image / deploy / pe / pe-guided / optimize / cleanup / tools / drivers）
manifests/                  全部清单（p4b、p4c、oem、optimize、pe、debloat、drivers、ed2k、immunity、registry、software、cleanup、tools…；cleanup/scripts 为清理 Python 脚本）
scripts/                    bootstrap、打包、测试报告、凭据登记
tests/                      单元与集成测试
docs/testing/               测试报告与证据
docs/design-system.md       界面设计系统（GNOME × MD3）
docs/                       使用与维护文档（见下方文档地图）
```

<a id="doc-map"></a>

### 文档地图

| 文档 | 讲什么 |
|---|---|
| [docs/quickstart.md](docs/quickstart.md) | 下载、首次运行、完整重装流程、升级卸载 |
| [docs/cli-reference.md](docs/cli-reference.md) | 全部命令、参数、退出码、示例 |
| [docs/manifests-schema.md](docs/manifests-schema.md) | 每类清单的字段与新增方法 |
| [docs/failure-recovery.md](docs/failure-recovery.md) | 失败时看哪里、怎么恢复、怎么回滚 |
| [docs/support-matrix.md](docs/support-matrix.md) | 支持哪些系统、固件、镜像与 FirPE 版本 |
| [docs/security.md](docs/security.md) | 权限、闸门、确认串、凭据、脱敏、联网行为 |
| [docs/pe-firpe.md](docs/pe-firpe.md) | FirPE 钩子原理、PE 构建与引导、合规提醒 |
| [docs/contributing.md](docs/contributing.md) | 开发环境、构建测试打包、Issue 提交 |
| [docs/architecture.md](docs/architecture.md) | 分层职责、目录说明、远程能力边界 |
| [docs/design-system.md](docs/design-system.md) | 界面设计系统（GNOME 骨架 × MD3 视觉） |
| [docs/testing/README.md](docs/testing/README.md) | VM 集成测试分级、证据与报告说明、完整重装回归清单 |
| [docs/testing/Full-Reinstall-Win10-Win11-test-report.md](docs/testing/Full-Reinstall-Win10-Win11-test-report.md) | Win10/Win11 四系统完整重装与 App v2 端到端测试报告 |
| [README-ENVIRONMENT.md](README-ENVIRONMENT.md) | 开发环境分阶段说明、离线载荷与 NuGet 配置细节 |

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch10"></a>

## 第十章：关于 FirPE 与第三方合规（这条请漂泊者认真看！）

FirPE 项目地址：<https://github.com/FirPE-Team>（官方网站：<https://firpe.cn/>）。

先说明白：这个工具的“PE 安装”不是自己写了一套 PE，而是**借用 [FirPE](https://github.com/FirPE-Team) 作为 hook（挂钩）来完成系统安装**——就像共鸣需要合适的媒介一样，只是搭了个顺风车。

大致流程：

1. 程序**不自带 PE**，漂泊者需要自己准备一份合法的 **FirPE ISO**。
2. `pe build` 会把 DesktopOps 的钩子脚本（`manifests/pe/assets/onBootFinished.cmd`）和载荷注入到 FirPE 的 WIM 里，借 FirPE 公开的 `pecmd.ini` hook 阶段（`%WinDir%\hooks\<stage>.cmd`，`onBootFinished` 是最后阶段），在 PE 启动收尾时自动把控制权交给 DesktopOps。
3. 用定制好的 WIM 启动进入 PE 后，DesktopOps 才接着按部署计划执行真正的安装步骤。
4. 一句话分工：**FirPE 负责把 PE 跑起来，DesktopOps 负责在 PE 里把系统装好**。FirPE 不是本项目的组件，本工具和 FirPE 项目也没有任何官方关联。

合规说明：

1. **PE 镜像、Windows 镜像要漂泊者自己合法获取**：本仓库和 Release 都不内置、不下载任何 PE/Windows 镜像、厂商软件或驱动。
2. 定制实现只是适配了 FirPE 公开的脚本钩子机制（`pecmd.ini` 内置 hook 阶段约定），**与 FirPE 项目没有任何官方关联**。
3. 用 FirPE 做出来的定制产物（含 FirPE 组件的 WIM）**不要跟着本仓库或 Release 一起分发**；如果确实要分发，请自行遵守 FirPE 的授权条款（README 旧版写作 LPL 2.0，全称与具体条款以 FirPE 仓库的 LICENSE 为准）以及其中各个第三方组件各自的许可。
4. 注入的钩子脚本（`manifests/pe/assets/onBootFinished.cmd`）是本仓库自己写的纯 ASCII 脚本，同样按本仓库的 MITNC-1.1 许可提供。
5. **美化小工具第三方说明**：UltraUXThemePatcher、MacType、OldNewExplorer 均不随本仓库或 Release 分发，仅在用户点击后从官方渠道下载或跳转官方页面；MacType 为 GPL-3.0 项目 `snowie2000/mactype`，仅按清单下载其官方发布包；成品主题由第三方站点致美化提供。字体修改模块基于 `Tatsu-syo/noMeiryoUI`（MIT）二创移植，详见上方“小工具二创说明”。安装或应用第三方主题、字体的风险由使用者自行承担，操作前请创建系统还原点。

**免责声明**：本软件按 MITNC-1.1 许可「按原样」提供，不附带任何担保（具体以 [LICENSE](LICENSE) 为准）。重装系统或修改配置可能导致数据丢失、开不了机，请先在虚拟机或能回滚的机器上验证好了再用于正式环境；使用风险由使用者自行承担。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="epilogue"></a>

## 尾声：愿你的终端常亮

漂泊者合上终端的时候，今州的天刚亮。

重装系统这件事，说到底不是一场战斗，而是一次有准备的出发：先体检、再备料、画好地图、带好钥匙、一步一步走完，最后把该调的都调顺。DesktopOps Assistant 不替漂泊者做决定，它只负责把每一步摊开、把风险说清、把退路写好。

本项目采用 [MITNC-1.1（MIT + No Capture License）](LICENSE) 提供源码（source-available，非 OSI 认证开源协议）：

- 除许可证第 2 节定义的“排除方”（Excluded Party）及其受限用途外，可以自由使用、复制、修改、合并、发布、分发、再许可和商用。
- 分发副本或实质性部分时，必须保留版权声明、完整许可证文本、`LicenseRef-MITNC-1.1` SPDX 标识及相关权利管理信息。
- 普通用户仍可把本项目内容交给第三方 AI 服务做本会话范围内的临时推理，但服务方不得留存、训练或用于其他被排除的用途。
- 第三方组件与素材仍遵循其各自许可证，不因本项目换证而改变。
- 完整条款见 [LICENSE](LICENSE)。

祝你重装顺利，漂泊者，愿你的终端常亮、没有无音区。有问题欢迎来提 Issue。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="credits"></a>

## 附章：沿途同行的灯火（引用的项目）

这趟潮汐任务能走完，并非漂泊者一人之力。以下项目与工具在文中被提及，或作为能力来源，在此记下名字与来处；它们各自归原作者与贡献者所有，许可与授权以各自仓库或官网为准。

| 项目 | 文中何处相遇 | 来处与说明 |
|---|---|---|
| FirPE | 第二、六、十章：PE 引导与 hook 环境 | [FirPE-Team](https://github.com/FirPE-Team) · <https://firpe.cn/>；本工具与其无官方关联，不分发其组件 |
| Dism++ | 第二、七章：优化目录导入与空间回收清理项 | [Chuyu-Team/Dism-Multi-language](https://github.com/Chuyu-Team/Dism-Multi-language) |
| Windows11轻松设置 | 第七章：系统设置优化清单的设置方向参考（`manifests/optimize/win11-easy-catalog.yaml`，参考 V1.14） | 作者快乐无极（远景论坛 `coolcool2013`）；闭源免费工具，未查到公开源码仓库或开源许可证，授权不明，以原作者发布为准；本项目未获授权，不内置、不分发原程序；条目由本项目独立整理 |
| 小鱼儿yr系统封装优化设置辅助工具 | 第七章：系统体验优化、常用垃圾清理与 OEM 品牌信息的设置方向参考 | 第三方系统优化工具，闭源免费、授权不明，授权以原作者发布为准；本项目未获授权，不内置、不分发原程序；条目由本项目独立整理 |
| No!! MeiryoUI | 第七章及“小工具二创说明”：字体修改模块的二创来源 | [Tatsu-syo/noMeiryoUI](https://github.com/Tatsu-syo/noMeiryoUI)；MIT，参考版本 TAG-3.5.2.1 |
| MacType | 第七章：字体渲染工具，按清单下载官方发布包 | [snowie2000/mactype](https://github.com/snowie2000/mactype)；GPL-3.0，不随本项目分发 |
| UltraUXThemePatcher | 第七章：主题解锁工具，从作者官网下载固定版本 4.6.1 | 不随本项目分发，授权与风险以作者官网为准 |
| OldNewExplorer | 第七章：资源管理器增强工具，仅跳转官方下载页 | 不随本项目分发，授权以原作者发布为准 |
| 致美化 | 第七章：成品美化主题下载入口 | <https://zhutix.com> |

也谢谢 Windows App SDK、WinUI 3、.NET、CommunityToolkit.Mvvm、YamlDotNet、xUnit、FluentAssertions、Moq 等官方与开源组件，以及每一位把坑填平、把文档写亮的同行者。

---

<div align="center">

[↑ 返回目录](#toc) · [下载最新版本](https://github.com/hupo-wheel/DesktopOps/releases) · [提交 Issue](https://github.com/hupo-wheel/DesktopOps/issues) · [查看源码](https://github.com/hupo-wheel/DesktopOps)

</div>
