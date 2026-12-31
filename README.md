<div align="center">

# DesktopOps

深空联合集团星炬学院后勤运维开发小组 · 桌面系统重装与运维工具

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
[![Release](https://img.shields.io/github/v/release/spacetrek-startorch-ops/desktopops?display_name=tag&label=Release&color=success)](https://github.com/spacetrek-startorch-ops/desktopops/releases)
[![Org](https://img.shields.io/badge/org-spacetrek--startorch--ops-24292f?logo=github)](https://github.com/spacetrek-startorch-ops)

[快速上手](docs/quickstart.md) · [下载安装版 / 便携版](https://github.com/spacetrek-startorch-ops/desktopops/releases) · [命令行参考](docs/cli-reference.md) · [架构说明](docs/architecture.md) · [失败恢复](docs/failure-recovery.md)

</div>

> [!TIP]
> **30 秒速览**
>
> - **是什么**：给手边这台 Windows 电脑做重装和善后的一套工具（界面 + 命令行）。
> - **能装在什么上**：Windows 10 1809 及以上 / Windows 11，64 位，需要管理员权限。
> - **怎么拿**：到 [Releases](https://github.com/spacetrek-startorch-ops/desktopops/releases) 下载安装版或便携版，普通用户不用装 .NET。
> - **底线**：默认只演练不动手，改系统前要你逐条确认，出问题能回滚。
> - **想直接开始**：先看 [快速上手](docs/quickstart.md)，照着顺序做就行；本篇第一章也是同一件事的简版。

> **一句话说明**：把「重装一台 Windows 电脑」这趟潮汐任务，拆成看得懂、能反悔、看得见记录的一步步。

> **这份文档写给谁**：写给第一次重装电脑的漂泊者，也写给阿布。凡是阿布听不懂的词，都会当场换成人话再讲一遍，保证连这位贪吃的小家伙都能听懂。

> **先对个暗号**：文中凡说「管理员」，都是指 **Windows 的系统管理员权限**（就是弹窗问你"要不要允许"的那个），**不是终末地的那位管理员**。

<a id="toc"></a>

## 目录

<details open>
<summary>展开 / 收起章节目录</summary>

- [序章：回到今州城的漂泊者](#prologue)
- [第一章：启程前的行囊](#ch1)
- [第二章：这工具到底干啥](#ch2)
- [第三章：出发前的体检](#ch3)
- [第四章：八步走完一趟潮汐任务](#ch4)
- [第五章：装完之后的补给站](#ch5)
- [第六章：小组的规矩——默认拒绝，不会乱来](#ch6)
- [第七章：星炬学院的值班室](#ch7)
- [第八章：借来的火把（FirPE 与第三方）](#ch8)
- [尾声：愿你的终端常亮](#epilogue)
- [许可证](#license)

</details>

---

<a id="prologue"></a>

## 序章：回到今州城的漂泊者

漂泊者又回到了今州城。

终端里的系统跑了太久，注册表像被残象啃过的废墟，启动项比无音区还乱。漂泊者盯着那块屏幕看了很久，最后决定：不修了，重来一次。

可重装系统从来不是一句「格式化」就能解决的。镜像从哪来、账户怎么设、PE 怎么进、装完还要调什么，每一步都像一条没有标点的潮汐任务，走错一个岔口就得从头再跑一遍。

于是今州城外多了一间亮着灯的值班室——**DesktopOps**。它不替漂泊者做决定，只负责把每一步摊开、把风险说清、把退路写好。

> **阿布**：「值班室？有吃的吗？」
>
> **答**：没有吃的，但有清单。门口挂的牌子是「深空联合集团星炬学院后勤运维开发小组」——说白了，组里就漂泊者一个人，这块牌子是为了让这套工具有个像样的名号、更好对外宣发才搭起来的。可牌子挂上了，活就按小组的规矩干：写清楚要做什么、先演练一遍、留好记录、出问题能退回原样。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch1"></a>

## 第一章：启程前的行囊

> **赶时间就直接看这里**：完整步骤都在 [docs/quickstart.md](docs/quickstart.md) 里（下载 → 打开 → 照顺序做）。下面是最短的那条路。

**普通用户不用装 .NET，也不用装 Visual Studio。** 打开 [Releases 页面](https://github.com/spacetrek-startorch-ops/desktopops/releases)，挑一个下载就行：

| 下载这个 | 适合谁 | 怎么用 |
|---|---|---|
| `DesktopOps-Setup-win-x64.exe` | 大多数人 | 双击，按提示下一步，开始菜单和桌面都有图标，也有正常卸载入口 |
| `DesktopOps-Portable-win-x64.zip` | 不想安装的人 | 解压到一个文件夹，双击里面的主程序就能用，不写安装项 |

**第一次打开会看到什么**：先弹一个权限确认，点「是」；程序做 9 项自检，结果显示在「执行」页；左边是两组菜单——「系统重装」（执行 / 部署向导 / 执行中心）和「重装后执行」（软件安装 / 系统清理 / 小工具），底下是日志和设置。找不到东西的时候，先翻这几处。

**用之前请确认：**

- 工具里**不含任何 Windows 镜像、PE 镜像、厂商软件或驱动**，这些要自己准备（请使用合法来源）。
- **镜像需要您自行下载和准备**；您也可以使用本工具进行镜像下载，但**不保证下载速度能跑满带宽**。
- 数据默认都放在 `C:\ProgramData\DesktopOps\`：日志、镜像缓存、设置、部署计划都在这里，找东西只认这一个地方。

**想自己编译的同行者**：需要 .NET 10 SDK（VS 2026 也可以）。仓库里有引导脚本 `scripts\bootstrap.ps1` 帮你把环境装好（断网可加 `-Offline`），然后 `dotnet build DesktopOps.sln` 与 `dotnet test DesktopOps.sln`。细节见 [docs/contributing.md](docs/contributing.md) 和 [README-ENVIRONMENT.md](README-ENVIRONMENT.md)。

更细的上手步骤见 [docs/quickstart.md](docs/quickstart.md)，支持范围见 [docs/support-matrix.md](docs/support-matrix.md)。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch2"></a>

## 第二章：这工具到底干啥

**它管的是你手边这一台电脑的重装和善后。** 不是远程控制工具，不会偷偷连到别人机器上；仓库里另有一套面向测试与编排的远程能力，但必须你显式指定目标才会启用，详见 [docs/architecture.md](docs/architecture.md)。

用厨房来打比方，普通重装像是一个人从头到尾手忙脚乱地做一桌菜；DesktopOps 更像后勤小组的配餐间：

| 厨房里的话 | 电脑里的事 |
|---|---|
| 先看冰箱和灶具能不能用 | 开机先做 9 项自检 |
| 备好食材，同一份食材不重复买 | 准备系统镜像，同样的只存一份 |
| 写好菜谱，标清放多少盐 | 生成配置单（`unattend.xml`），逐条能对比改了啥 |
| 先摆盘给人看，不动锅 | 先出「部署计划」，只写计划、不碰磁盘 |
| 进后厨按菜谱开火 | 重启进 PE（一个临时的迷你系统）按计划装系统 |
| 上菜后再调味、收拾 | 装完系统后配设置、装软件、清垃圾 |

界面是 WinUI 3 做的窗口（就是 Windows 原生风格的桌面程序），外壳按 GNOME 的规矩排，颜色按 Material 3 调色——说人话就是：**按钮摆得整齐，颜色跟着你的壁纸走**。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch3"></a>

## 第三章：出发前的体检

动手之前，程序先给电脑「量体温」，一共 9 项，不合格的会当场说清楚：系统版本够不够、是不是 64 位、有没有管理员权限、有没有读镜像用的工具、运行时够不够新、硬盘空间够不够、两个文件夹能不能写、网卡有没有启用。

说人话就是这些门槛：

- **系统**：Windows 10 1809 或更高、Windows 11，且必须是 64 位（32 位不支持）。
- **权限**：启动时会弹管理员权限确认，点「是」就行。
- **空间**：缓存盘至少空 2 GB 才能跑，建议 10 GB 以上。
- **网络**：没有网卡也能用本地或局域网共享的离线镜像，只是不能从网址下载。

> **阿布**：「9 项里没过怎么办？」
>
> **答**：前六项真过不去，就别勉强了；只有网络那项不过，离线装照样能走。体检结果会实时写进日志，界面「日志」页同步显示。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch4"></a>

## 第四章：八步走完一趟潮汐任务

漂泊者把整个流程摊在终端上，一共八件事。先看一张地图（图里按实际先后排：PE 得先定制好，才能进 PE 安装）：

```mermaid
flowchart TD
    A["体检<br/>9 项自检，不合格先说"] --> B["备镜像<br/>本地 / 局域网 / 网址 / P2P"]
    B --> C["写配置<br/>账户、设备名、网络"]
    C --> D["出计划<br/>只写计划，不碰磁盘"]
    D --> E["PE 定制<br/>钩子注入，源镜像只读"]
    E --> F["进 PE 安装<br/>按计划把系统写进盘"]
    F --> G["装完优化<br/>设置、隐私、电源、更新"]
    G --> H["重装后执行<br/>软件、清理、小工具"]
```

1. **先体检**：就是上一章那 9 项，有问题提前说。
2. **准备镜像**：从本地文件夹、局域网共享或网址拿系统安装镜像，也支持粘贴 ED2K / 磁力链接自动分段下载。自动核对 SHA256（就是给文件算个"指纹"，对不上就拒绝）、支持断点续传；同一个镜像只缓存一份。
3. **做配置**：在界面里填账户、电脑名、要不要加域、固定 IP、DNS 预设等，自动生成一份配置单，还能逐条对比改了啥。
4. **先出计划**：真正动手前，先生成一份「部署计划」给你审核，只写计划文件、不碰磁盘。
5. **进 PE 安装**：借定制的 [FirPE](https://github.com/FirPE-Team) 引导，重启后按计划装系统；确认串对不上就不干活，避免手滑。
6. **装完再优化**：安全基线、隐私遥测、开始菜单布局、电源、更新策略、软件 / 驱动 / OEM 信息等一大堆配置项，全部由清单驱动，可以反复执行，每项都有回滚说明。
7. **PE 定制**：用你自己合法获取的 FirPE 镜像做钩子注入，生成能让 DesktopOps 自动运行的 PE 文件；**源镜像只读，不会被改**。
8. **重装后执行**：装软件、清垃圾、跑小工具，以及优化清单的导入 / 校验 / 审计。

关于「进 PE」这一步，多解释一句：PE 是一个临时的迷你 Windows，系统得先退出、由它接手，才能把新系统写进原来的盘里。DesktopOps 不自带 PE，只借用 FirPE 公开的钩子机制，详见第八章。

真正执行前还要两把「共鸣密钥」：一串必须一模一样输入的确认串，以及一张一次性的签名授权信封。说人话就是：**得本人亲口说一次"我确定"，还得有一张有时效、只能刷一次的通行证**，防止误操作或重放。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch5"></a>

## 第五章：装完之后的补给站

系统装好不等于收工。左边菜单「重装后执行」这一组，就是小组的补给站：

- **软件安装**：按用途分成几批列出软件（运行库、影音创作、办公与 AI、日常桌面、游戏、网络实验、开发工具）。先自动下载，再由你点卡片上的「安装」逐个执行；能查到版本号的可以单个更新或一键更新，卸载前会再问一次。下载线路会先测速，国内镜像能通就优先走国内，全挂了才回退官方源。
- **系统清理**：进页面就后台只读扫描、显示预计能省多少空间；默认只勾低 / 中风险项，高风险项要你再确认一次，删除不可恢复。
- **小工具**：转移家目录到别的盘、主题解锁、字体渲染、字体修改、成品主题跳转等，全部由清单驱动，支持先「预演」看看会干嘛。
- **优化目录工具**：把别人整理的优化清单导入、校验、按不同 Windows 版本查重名与冲突。

> **阿布**：「怎么老说清单？能吃吗？」
>
> **答**：清单就是一张写好的采购单，放在 `manifests/` 目录里。想加个软件、改个设置，改清单就行，不用改程序代码——这也是一个人维护时不靠记性的办法：下次打开还是同一套做法，别人来看也一眼能懂。

界面外观也随你：默认从当前壁纸取色（取不到就回退系统强调色，再回退默认蓝），「设置」页能切 9 种配色方案、4 档对比度。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch6"></a>

## 第六章：小组的规矩——默认拒绝，不会乱来

牌子虽然是一个人挂的，规矩却按小组的标准来，这也是整个程序的设计底线：

**默认拒绝。** 所有会改系统的动作，默认都停在「只看计划」的模式；要真动手，得连过三道闸门：

| 闸门 | 守在哪 | 怎么放行 |
|---|---|---|
| 第一道：先演练 | 命令行与界面 | 默认只出计划；`--dry-run`（只演练）与 `--allow-mutations`（真动手）必须二选一 |
| 第二道：本人确认 | 弹窗与确认串 | 点确认，或输入一模一样的确认串，对不上就不干活 |
| 第三道：红线签字 | 标成红线的步骤 | 逐条批准；没批准的直接跳过，不会偷偷联网或改东西 |

过了闸门，还有这几条兜底：

- **每一步都能重来**：步骤可以反复执行；万一被强杀，重跑会自动跳过已完成的部分。
- **留痕**：所有系统命令走同一个出口，有日志、有退出码、能追溯；日志和报告会自动给密码打码。
- **有退路**：每个步骤都写了回滚说明，出问题看 [docs/failure-recovery.md](docs/failure-recovery.md)。

> **阿布**：「那密码呢？会不会被写进日志？」
>
> **答**：不会。密码用 Windows 自带的加密方式存本地，明文只在临时子进程里出现，不进仓库、不进日志、不进报告。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch7"></a>

## 第七章：星炬学院的值班室

本仓库归属 **[深空联合集团星炬学院后勤运维开发小组](https://github.com/spacetrek-startorch-ops)**（`spacetrek-startorch-ops`），定位是**桌面系统重装与运维工具**。

这里说清楚：**这个小组目前只有一个人**，是项目从个人账号迁到组织名下时，为更好地对外宣发搭起来的一套名号与门面；代码仍由这位开发者独立维护。但门面不是空壳——挂上小组的牌子之后，做事方式也按小组的标准固定下来：**清单化、先演练、留记录、看得懂**。

一个人的「值班室」长这样：

| 地方 | 放什么 | 说人话 |
|---|---|---|
| `manifests/` | 全部清单 | 补给单：装什么、改什么，都写在这儿 |
| `src/` | 六个工程 | 界面、大脑、手脚、命令行，以及两个预留位 |
| `scripts/` | 引导、打包、测试报告脚本 | 开工前的准备工具和交付工具 |
| `tests/` | 单元与集成测试 | 每次改动后的自检 |
| `docs/` | 使用与维护文档 | 操作手册与演练记录 |
| `AGENTS.md` | 项目约束 | 作业规程 |

六个工程的分工，一句话版：`App` 是界面，`Core` 是大脑（只判断该不该做），`Infrastructure` 是手脚（真去调系统命令），`Cli` 是命令行入口，`Plugins` 与 `Agent` 目前是预留的空位。详见 [docs/architecture.md](docs/architecture.md)。

**操作手册（文档地图）**：

| 文档 | 讲什么 |
|---|---|
| [docs/quickstart.md](docs/quickstart.md) | 下载、首次运行、完整重装流程、升级卸载 |
| [docs/cli-reference.md](docs/cli-reference.md) | 全部命令、参数、退出码、示例 |
| [docs/manifests-schema.md](docs/manifests-schema.md) | 每类清单的字段与新增方法 |
| [docs/failure-recovery.md](docs/failure-recovery.md) | 失败时看哪里、怎么恢复、怎么回滚 |
| [docs/support-matrix.md](docs/support-matrix.md) | 支持哪些系统、固件、镜像与 FirPE 版本 |
| [docs/security.md](docs/security.md) | 权限、闸门、确认串、凭据、脱敏、联网行为 |
| [docs/pe-firpe.md](docs/pe-firpe.md) | PE 钩子原理、构建与引导、合规提醒 |
| [docs/contributing.md](docs/contributing.md) | 开发环境、构建测试打包、Issue 提交 |
| [docs/architecture.md](docs/architecture.md) | 分层职责、目录说明、远程能力边界 |
| [docs/design-system.md](docs/design-system.md) | 界面设计系统（GNOME 骨架 × MD3 视觉） |
| [docs/testing/README.md](docs/testing/README.md) | 虚拟机演练分级、证据与报告说明 |
| [README-ENVIRONMENT.md](README-ENVIRONMENT.md) | 开发环境与离线载荷、NuGet 配置细节 |

**演练记录**：`docs/testing/` 里放着 Win10 / Win11 多系统完整重装的端到端测试报告与各项检查清单。自己定的规矩是：先在虚拟机里把整套流程跑通、留下证据，再谈用于正式环境——这也是对外宣发时拿得出手的东西。

**技术栈**（看不懂可以跳过）：C# 14 / .NET 10、WinUI 3 + Windows App SDK 2.7、CommunityToolkit.Mvvm、YAML 清单（YamlDotNet）、xUnit + FluentAssertions + Moq 做测试。界面只用 WinUI 3，不用 WPF / WinForms / WebView2。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="ch8"></a>

## 第八章：借来的火把（FirPE 与第三方）

FirPE 项目地址：<https://github.com/FirPE-Team>（官网：<https://firpe.cn/>）。

先说明白：这个工具的「PE 安装」不是自己写了一套 PE，而是**借用 FirPE 公开的钩子机制来完成系统安装**——就像共鸣需要合适的媒介，只是搭了个顺风车。一句话分工：**FirPE 负责把临时系统跑起来，DesktopOps 负责在里面把系统装好**。FirPE 不是本项目的组件，双方也没有任何官方关联。

合规说明，请认真看：

1. **PE 镜像、Windows 镜像要自己合法获取**：本仓库和 Release 都不内置、不下载任何 PE / Windows 镜像、厂商软件或驱动。
2. 用 FirPE 做出来的定制产物**不要跟着本仓库或 Release 一起分发**；如确需分发，请自行遵守 FirPE 的授权条款（以 FirPE 仓库的 LICENSE 为准）及其第三方组件各自的许可。
3. 美化小工具（UltraUXThemePatcher、MacType、OldNewExplorer）均不随本仓库或 Release 分发，只在你点击后从官方渠道下载或跳转官方页面；字体修改模块基于 `Tatsu-syo/noMeiryoUI`（MIT）二创移植。安装或应用第三方主题、字体的风险由使用者自行承担，操作前请创建系统还原点。
4. 也谢谢 Windows App SDK、WinUI 3、.NET、CommunityToolkit.Mvvm、YamlDotNet、xUnit、FluentAssertions、Moq 等官方与开源组件，以及每一位把坑填平、把文档写亮的同行者。

**免责声明**：本软件按 MITNC-1.1 许可「按原样」提供，不附带任何担保（具体以 [LICENSE](LICENSE) 为准）。重装系统或修改配置可能导致数据丢失、开不了机，请先在虚拟机或能回滚的机器上验证好了再用于正式环境；使用风险由使用者自行承担。

<p align="right"><a href="#toc">↑ 返回目录</a></p>

---

<a id="epilogue"></a>

## 尾声：愿你的终端常亮

漂泊者合上终端的时候，今州的天刚亮，值班室的灯还留着。

重装系统这件事，说到底不是一场战斗，而是一次有准备的出发：先体检、再备料、画好地图、带好钥匙、一步一步走完，最后把该调的都调顺。DesktopOps 不替漂泊者做决定，它只负责把每一步摊开、把风险说清、把退路写好。

> **阿布**：「所以……到底要不要重装？」
>
> **答**：先看计划，再点确认。想反悔，随时可以退回原样。

祝你重装顺利，漂泊者，愿你的终端常亮、没有无音区。有问题欢迎来 [提 Issue](https://github.com/spacetrek-startorch-ops/desktopops/issues)。

---

<a id="license"></a>

## 许可证

本项目采用 **MITNC-1.1（MIT + No Capture License）** 授权。

任何人均可自由使用、修改、分发本代码；但依据该许可证定义，
以不对称方式限制公众合法研究或访问的实体及其关联方不在授权范围内。
完整条款见 [LICENSE](LICENSE) 文件。

---

<div align="center">

[↑ 返回目录](#toc) · [下载最新版本](https://github.com/spacetrek-startorch-ops/desktopops/releases) · [提交 Issue](https://github.com/spacetrek-startorch-ops/desktopops/issues) · [查看源码](https://github.com/spacetrek-startorch-ops/desktopops)

<sub>深空联合集团星炬学院后勤运维开发小组 · 一个人维护，也按小组的规矩办事</sub>

</div>
