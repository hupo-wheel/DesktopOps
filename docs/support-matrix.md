# 支持矩阵

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下文简写为“管理员（非终末地）”。

这份表回答三个问题：**能装在什么机器上、能重装哪些系统、哪些组合没验证过**。标“待核实”的条目是仓库里存在两种说法、尚未统一的地方，别当成承诺。

## 1. 运行 DesktopOps 的机器（宿主机）

| 项 | 支持 | 说明 |
|---|---|---|
| 操作系统 | Windows 10 1809（Build 17763）或更高；Windows 11 | 启动自检测的是 Build ≥ 17763，安装器同样要求 10.0.17763 起。下限来自 WinUI 3 / Windows App SDK 2.7（支持 1809+），.NET 10 自身可低至 1607 但被 UI 框架卡住 |
| 架构 | x64 | 32 位不支持；安装器限制 `x64compatible`；ARM64 未验证（按不支持对待） |
| 权限 | 管理员（Windows 系统权限，非终末地） | 主程序清单 `requireAdministrator`；CLI 的部署、PE、DISM 相关命令同样需要 |
| .NET | .NET 10 运行时（自包含发布时不需要） | 开发需要 .NET SDK 10（`global.json`：10.0.100，rollForward = latestFeature） |
| 界面框架 | WinUI 3 + Windows App SDK 2.7.0 | 解包模式（`WindowsPackageType=None`），WinAppSDK 自包含，不依赖系统级 Windows App Runtime |
| 界面风格 | GNOME 外壳 × Material 3（MD3）视觉层 | 仅用 WinUI 3 原生资源字典与模板；详见 [design-system.md](design-system.md) |
| 磁盘空间 | 缓存盘可用 ≥ 2 GB 才能跑，建议 ≥ 10 GB | 大镜像另算；部署用缓存（wimcache）还要额外空间（清单留 10% 余量） |
| 显示 | 100% DPI 已实机验证 | 125% / 150% 缩放未实机切换验证 |
| 网络 | 有网卡最佳 | 没有网卡只影响 HTTP 源，本地/SMB 源仍可用 |

**关于 TFM `net10.0-windows10.0.22621.0` 与 `SupportedOSPlatformVersion=10.0.17763.0`**：22621 是项目编译时使用的 Windows SDK 目标版本，不是“只能跑在 Win11”的硬门槛；各工程通过 `SupportedOSPlatformVersion` 声明最低支持 1809（17763），平台兼容性分析器按此基线检查（CA1416），实际运行门槛以启动自检（Build 17763）与安装器（`MinVersion=10.0.17763`）为准。

## 2. 被重装的目标系统（镜像与部署）

| 项 | 支持 | 说明 |
|---|---|---|
| 镜像内系统版本 | Windows 10 22H2、Windows 10 LTSC 2019、Windows 11 26H2、Windows 11 LTSC 2024 已做完整重装与 App v2 端到端实测 | 详见 [testing/Full-Reinstall-Win10-Win11-test-report.md](testing/Full-Reinstall-Win10-Win11-test-report.md)；其它版本未逐一验证 |
| 镜像格式（向导索引与探测） | WIM、ESD、ISO | WIM/ESD 直接读取；ISO 自动只读挂载定位 `sources\install.wim`/`install.esd`，索引与预装应用探测结束都在 `finally` 卸载；`.swm` 明确提示暂不支持 |
| 镜像格式（CLI 探测） | ISO 只读挂载探测 | `image inspect --iso`；结束自动卸载并复查无残留 |
| 部署应用 | `install.wim` / `install.esd` 均可 `/Apply-Image` | 规则 C06：一视同仁 |
| MCT 加密 ESD | 不支持离线挂载 | NetFx3 跳过并进人工待办（规则 P05） |
| `.swm` 拆分镜像 | 不支持 | — |
| 可选功能 | 仅 NetFx3（离线） | 只在镜像带 `sources\sxs` 时启用；缺源跳过；禁止联网下载 |
| 固件 / 分区表 | UEFI + GPT（方案 R 的前提） | 规则 C02 阻断非 UEFI/非 GPT。CLI 有 `--boot-mode legacy`（MBR + 活动分区 + `bcdboot /f BIOS`），但与 C02 的放行条件不一致，**legacy 组合是否被正式支持：待核实** |
| 磁盘布局 | 方案 A/F/R 中仅方案 R（保留 ESP/MSR/恢复分区，只重装 Windows 分区）在 CLI 闸门 2 放行 | 其它方案未开放 |
| 分区阈值（`p4c/deploy.yaml`） | ESP ≥ 300 MB；MSR = 16 MB；Windows 分区 ≥ 20 GB；恢复分区 ≥ 990 MB 且可用 ≥ 250 MB | 低于阈值按规则处理（C05 阻断，其余警告） |
| 硬盘控制器 | 常规 SATA/NVMe/AHCI；Intel VMD / AMD RAID 需自带阵列驱动 | 备份里找不到阵列驱动时 `drivers prepare` 会阻断 |

## 3. 引导与 PE

| 项 | 支持 | 说明 |
|---|---|---|
| 引导方式 | 借 FirPE（当前适配 2.1.1） | 结构指纹：卷标 `^FIRPE`、`BOOT/11PEX64.WIM`、`BOOT/BOOT.SDI`、`BOOT/BCD`、WIM ≥ 512 MB |
| 引导注册 | 一次性 bootsequence（`pe boot register`） | 暂存必须在系统盘，默认 `C:\DesktopOpsPE` |
| PE 模式 | `manual` / `auto` / `probe` | manual 最多 3 次确认串，主机端 CNG 高保护（`ForceHighProtection`）签发信封；auto 使用独立自动机器密钥静默签发（无 CNG 弹窗/密码），PE 还需命令行 `--auto` 且仅在 `rebootOnSuccess=true` 时自动重启；probe 永不重启 |
| PE 构建 | WIM 副本 + 钩子 + 载荷 | 不改源 ISO；默认 dry-run |
| 虚拟机演练 | VMware Workstation（`deploy --stage host` 默认 `vmrun` 路径） | 非 VMware 环境未验证 |
| 测试远程通道 | WinRM（默认端口 5985） | 目标必须显式指定且不能是本机；修改本机 TrustedHosts 属人工红线 |

## 4. 功能能力矩阵

| 能力 | 入口 | 状态 |
|---|---|---|
| 启动自检（9 项） | 界面「执行」 | 已实现 |
| 镜像获取：本地 / SMB / HTTP(S) | 界面向导、核心服务 | 已实现 |
| 镜像获取：ED2K / BitTorrent | 界面向导（`P2PLinkParser` + 下载器） | 已实现；ED2K 服务器列表在 `manifests/ed2k/servers.yaml` |
| SHA256 校验、断点续传、按哈希去重 | 同上 | 已实现 |
| `unattend.xml` 生成/对比/导出 | 界面向导第 1–7 步 | 已实现 |
| 离线注册表注入 | `manifests/registry/*.json` | 已实现，默认干跑 |
| 部署计划（dry-run） | `deploy --plan` | 已实现，仅方案 R |
| 破坏性部署（格式化/Apply-Image/BCD） | `deploy --stage deploy` / PE 内 `pe-guided` | 已实现，需三重闸门与确认串 |
| 在线后配置 baseline/full/rollback | `remote configure/rollback` | 已实现；full 的软件/驱动/可选功能/OEM 卸载需逐条批准 |
| 系统去臃肿（AppX/优化/Defender 策略停用） | `remote debloat` | 已实现 |
| 驱动探测/备份/准备/WU 候选/更新比对/抓取 | `drivers` | 已实现；`check-update` 只读比对官方更新源，`fetch` 默认 dry-run、真实下载需 `--allow-vendor-download --allow-mutations`，未钉住 SHA-256 时回退备份，音频伴侣组件延后首登 |
| 优化目录导入/校验/审计 | `optimize` | 已实现 |
| 软件安装与检测（按用途分类 P0–P6；计划按依赖先行拓扑排序） | 界面「软件安装」 | 已实现；支持 `exe/msi/msix/zip` 安装包、winget、直链（`direct`）、`command`（`pip install`）、`scoop` 引导安装、`uvTool` 与 `userBinZip`（通用通道，当前清单未声明条目），以及 `download.type: api` 官方入口动态解析（GET/POST 官方入口 + 正则捕获组提取直链，支持 `{timestamp}` / `{timestamp_ms}` / `{nonce}` / `{md5(...)}` 模板签名（URL 与请求头值），响应解码与 HTTPS 校验，首轮候选全失败自动重解析重试一次，日志不落签名 URL）。下载完整性：`download.sha256` 可配置；GitHub Release 使用 API digest 或清单 sha256（两者都有须一致），HTML 回退必须有清单 sha256；Scoop `install.ps1` 固定 commit URL + sha256，执行后清理一次性引导脚本。zip / userBinZip 采用暂存 + 备份 + 失败回滚，拒绝覆盖重解析点。Scoop 装入 `%USERPROFILE%\scoop`（写 `HKCU` 用户 PATH），uv 工具 shim 位于 `%USERPROFILE%\.local\bin`（写 `HKCU` 用户 PATH）。检测覆盖注册表 Uninstall、Appx/MSIX 与 `detect.filePaths`；纯文件命中显示「已安装但版本未知」，不提供一键更新。卸载须确认：常规条目及有注册表/Appx 匹配的条目走程序和功能 / Appx 通道；无系统卸载项的 `uv`、`ww-climanager` 按清单 `uninstall` 走 `python -m pip uninstall` / `uv tool uninstall` 并复核；Scoop 本体不提供卡片自动卸载，只给手动命令；清单加载时交叉校验安装命令与 `uninstall.packageName` 一致（不一致 fail-closed），纯 `filePaths` 且无 `uninstall` 规则的条目服务层返回手动卸载提示；2026-12-29 已在 Win10 22H2 一次性 VM 真实验收 uv/ww 卸载与 Scoop 手动提示 |
| 软件源镜像测速选路 | 界面「软件安装」（安装及装后配源） | 已实现；对 Scoop 本体源、Scoop main bucket、pip 索引三组源试跑测速（延迟/吞吐加权），空响应与非索引 HTML 错误页判为不健康；国内线路正常时 CN 优先，仅全部镜像失败才回退官方源主线；无 git 时 zip 选择优先健康且带 `zipUrl` 的候选，再回退官方 zip；装后写入 `scoop config` / `bucket` 与 `pip config`（bucket 删除失败中止、添加失败自动恢复旧源；pip 兼容带引号/键名输出并区分缺键与执行失败；写源失败仅告警，不改变已成功的安装结果）。环境变量 `PIP_INDEX_URL` 非空时优先于 pip 配置并给出提示（与 pip 官方优先级一致：命令行 > 环境变量 > 配置文件）。bucket 内具体软件安装包仍从 GitHub / 官网 CDN 下载 |
| pwsh 补全配置 | 界面「软件安装」（装后处理） | 已实现；仅作用于 pwsh 7 当前用户的 `Profile.ps1` 受管区块及同级 `completions\` 下的 `uv` / `pip` / `ww` 脚本，Windows PowerShell 5.1 不改动；执行策略为 `Restricted` 时仅给出提示、不自动修改策略；补全生成或写入失败仅降级告警 |
| 流氓软件静默安装免疫 / OEM 品牌信息 | `manifests/immunity`、`manifests/oem` | 清单已存在；由首登脚本/相关流程消费 |
| 垃圾清理（系统清理） | 界面「系统清理」、`cleanup scan/run` | 已实现；清单驱动（`manifests/cleanup/` 含 Dism++、常用垃圾清理与 DesktopOps Python 清理项：WPS 旧版残留、桌面失效快捷方式、截图目录、内核诊断残留、Prefetch、驱动仓库旧驱动包、被取代 Appx、此电脑第三方快捷方式等）；进入页面后台只读扫描，默认勾选低/中风险项，高风险不默认勾选且执行须确认，默认 dry-run，删除不可恢复 |
| 小工具 | 界面「小工具」、`tools list/run` | 已实现；内置 Python 运行时（官方 embeddable 3.15.3，首次解压到 ProgramData，经 `IProcessRunner` 子进程隔离执行，同时供系统清理 Python 脚本使用；当前小工具清单无 Python 条目）、家目录迁移（在线常用文件夹 / 离线完整配置文件 / 恢复注册表备份，先备份后执行）、UltraUXThemePatcher 官方下载+安装+patched 探测、MacType 官方安装包（加权选路 + SHA256）、OldNewExplorer 官方页跳转+安装检测、No!! MeiryoUI 移植字体修改（备份/恢复/MacType 冲突检测）、zhutix.com 跳转；清单 `manifests/tools/`，默认 dry-run |
| 代理进程 | `DesktopOps.Agent` | **Phase 0 骨架**，只打印版本与阶段提示 |
| 插件系统 | `DesktopOps.Plugins` | 占位工程，当前无实际 provider |
| MSIX 打包 | — | 当前仓库无 MSIX 工程；发布形态为解包自包含 |

## 5. 明确不支持 / 未验证

- 32 位系统、ARM64。
- `.swm` 拆分镜像、MCT 加密 ESD 的离线挂载。
- 方案 A/F（仅保留方案 R）。
- 非 VMware 的宿主机自动化（`deploy --stage host`）。
- 125% / 150% DPI 实机切换、多主题多 DPI 截图验收。
- MSIX 安装方式。
- 自动回滚分区/格式化/引导改动。
