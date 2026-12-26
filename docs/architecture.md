# 架构与仓库结构

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下文简写为“管理员（非终末地）”。

## 1. 一句话看懂分层

DesktopOps 就像一个分工明确的小队：

| 层 | 干什么（大白话） | 不干什么 |
|---|---|---|
| `DesktopOps.App` | 界面：WinUI 3 窗口、向导、日志页、设置页 | 不直接调系统命令 |
| `DesktopOps.Core` | 大脑：领域模型、规则判断、编排、确认串构造、清单对应的模型 | 不直接碰系统（靠接口） |
| `DesktopOps.Infrastructure` | 手脚：真正去调 DISM、注册表、进程、WinRM、DISM/PE 构建、读写文件 | 不做“该不该做”的判断 |
| `DesktopOps.Plugins` | 预留的扩展位（provider） | 目前是**占位工程，没有实际源码** |
| `DesktopOps.Agent` | 预留的代理进程（未来用于 WinPE/首登执行） | 目前是 **Phase 0 骨架**：`Program.cs` 只打印版本与阶段提示 |
| `DesktopOps.Cli` | 命令行入口：把 Core + Infrastructure 串起来给人/脚本用 | — |

所有会“改系统”的外部命令都要经过 `IProcessRunner` 这层统一出口：有日志、有退出码，能 mock、能测试、能追溯。内置 Python 运行时也由 `IProcessRunner` 启动子进程；系统清理 `pythonScript` 脚本内部的 `pnputil`/PowerShell 通过受控 subprocess 捕获退出码与输出，并只以最后一行 JSON 结果回传。

## 2. 源码目录速查

### `src/DesktopOps.Core`

| 目录 | 管什么 |
|---|---|
| `Deployment/` | 部署规则目录（C/R/P 三组）、确认串构造与校验、部署相关模型 |
| `Unattend/` | `unattend.xml` 的模型、生成、差异对比、校验 |
| `Images/` | 镜像来源模型、来源校验、P2P 链接解析（ED2K/磁力）、缓存布局约定 |
| `SelfCheck/` | 启动自检服务与 9 项判定阈值 |
| `Registry/` | 离线注册表注入模型 |
| `Remote/` | `IRemoteExecutor` 接口、远程计划模型 |
| `Execution/` | 执行计划/步骤模型、journal 断点续跑抽象 |
| `Drivers/`、`Cleanup/`、`Tools/`、`Software/`、`Network/`、`Settings/`、`Logging/` | 对应领域的模型与接口（`Tools/` 含目录/执行/处理器与 `IPythonRuntime` 契约；`Software/` 含安装计划、本机检测、版本比较、更新与卸载契约） |
| `Design/` | MD3 取色与配色算法（莫奈取色、9 方案 × 4 对比度、49 个角色） |

### `src/DesktopOps.Infrastructure`

| 目录 | 管什么 |
|---|---|
| `Processes/` | `IProcessRunner` 实现（统一命令出口） |
| `Dism/` | DISM 封装（索引读取、挂载、Apply-Image 等） |
| `Deployment/` | 部署链执行（宿主机段、WinRE 段、PE 段）、首登脚本构建 |
| `Pe/` | `pe build`、`pe boot`、`pe-guided` 的执行实现与计划/报告落盘 |
| `Images/` | 镜像获取（本地/SMB/HTTP 断点续传与去重）、多源选路编排（探测/评分/历史指标/自动切换，见 `Images/Routing/`）、P2P 下载器（Aria2 Next ED2K/BT + 内置回退） |
| `Configuration/` | P4-B 在线后配置：脚本生成（Apply/Base/Rollback）、计划工厂、报告构建 |
| `Debloat/` | 去臃肿三阶段脚本构建 |
| `Drivers/` | 驱动探测、备份、准备、WU 过滤 |
| `Optimization/` | 优化清单导入/校验/审计 |
| `Immunity/`、`Oem/`、`Software/`、`Cleanup/`、`Tools/` | 免疫占位、OEM 信息、软件目录/安装/本机状态探测（注册表 Uninstall + Appx/MSIX、版本比较、更新与卸载）/下载选路、清理清单加载/路径守卫/文件与注册表引擎/清理服务（含 `pythonScript` 经内置 Python 执行）、小工具清单加载/处理器分派/状态探测/内置 Python 运行时（embeddable 解压 + IProcessRunner 子进程执行，同时服务小工具与系统清理）/安装包下载（复用 `DownloadRouteSelector`）/字体修改（移植自 noMeiryoUI）/家目录迁移（常用文件夹在线迁移、配置文件离线迁移与注册表备份恢复） |
| `Remote/` | `WinRmRemoteExecutor` 与结果解析 |
| `SelfCheck/` | 系统事实采集（`WindowsSelfCheckProbe`） |
| `Paths/` | 统一的目录布局 `DesktopOpsPaths` |
| `Settings/` | `settings.json` 读写（损坏/缺失回退默认） |
| `Logging/` | 结构化 JSONL 日志 |
| `Desktop/`、`Fonts/`、`Security/`、`Manifests/`、`Imaging/`、`Execution/`、`Registry/` | 桌面/壁纸采样、字体引导、DPAPI 等安全封装、清单加载、映像工具、执行器、注册表操作 |

### `src/DesktopOps.Cli/Commands`

每个文件对应一个命令族：`RemoteCommands`、`ImageCommands`、`DeployCommands`、`StageCommands`、`PeCommands`、`PeGuidedCommands`、`OptimizeCommands`、`CleanupCommands`、`ToolsCommands`、`DriversCommands`、`DebloatCommands`、`P4BConfigureCommands`；`CommandOptions` 负责参数解析，`CliRuntime` 负责运行时装配。参数以 [cli-reference.md](cli-reference.md) 为准。

### `src/DesktopOps.App`

- `Views/`：执行页、部署向导各步骤（目标/镜像源/镜像选择/账户/域名加入/网络配置/确认）、执行中心、优化步骤页、软件安装页、系统清理页、小工具页（清单卡片、状态胶囊、预演/主操作/打开官网、字体设置对话框）、日志页、设置页。
- `Services/`：主题服务、设置服务、日志存储、向导会话、PE 部署服务、快捷键/导航等。
- `Design/Tokens/`、`Themes/`、`Controls/`、`Strings/`：MD3 令牌、GNOME 主题字典、自绘控件（HeaderBar、Toast、Spinner 等）与中文文案字典。

界面约束（颜色只用主题资源、GNOME 骨架 × MD3 调色、动效时长等）与守卫测试见 [design-system.md](design-system.md)。

### 其他顶层目录

| 目录 | 内容 |
|---|---|
| `manifests/` | 全部清单，见 [manifests-schema.md](manifests-schema.md)；`cleanup/scripts/` 放系统清理 Python 脚本（如 `cleanup_ops.py`） |
| `scripts/` | `bootstrap.ps1`（环境引导）、`package.ps1`（打包）、`test-report.ps1`（测试报告）、`vm-credential.ps1`（凭据登记）、`installer.iss`（Inno Setup 脚本）、`monet-oracle/`（取色黄金向量生成） |
| `tests/` | `DesktopOps.Core.Tests`、`DesktopOps.Infrastructure.Tests`、`DesktopOps.Integration.Tests` |
| `docs/` | 本套文档与 `docs/testing/`（测试报告与证据） |
| `templates/diskpart/` | `pe-guided prepare` 用的 diskpart 模板 |
| `artifacts/` | 构建/测试/打包产物与日志（不入库为宜） |
| `packages/` | 离线引导用的载荷目录（`dotnet/`、`NuGetOffline/`、`NuGetCache/`、`git/`） |

## 3. 数据目录（`C:\ProgramData\DesktopOps\`）

| 子目录/文件 | 谁写 | 用途 |
|---|---|---|
| `logs\desktopops-yyyyMMdd.jsonl` | App/Cli | 结构化日志 |
| `cache\images\objects\<sha256>\<文件名>` | 镜像获取 | 按哈希去重的镜像缓存 |
| `cache\software\` | 软件安装 | 已下载的安装包 |
| `inbox\` | 用户 | 自备离线安装包收件箱 |
| `software-tools\` | 软件安装 | 便携工具解压目录 |
| `python\3.15.3\` | App/Cli | 首次使用时从随包 `assets\python\python_embed_3153.zip`（官方 `python-3.15.3-embed-amd64`）解压的内置 Python 运行时（持久目录，不随缓存清理删除；系统清理 Python 清理项与小工具共用） |
| `settings.json` | App | 界面设置 |
| `post-deploy.json` | PE 部署 / App | 部署后首登自动安装快照（已勾选的软件 ID）；首登安装流程结束或取消后由 App 自删 |
| `debloat\`、`optimize\`、`immunity\`、`oem\` | 首登系统任务 | AppX 删除/系统优化等首登结果、脚本与汇总（`*-summary.json`、`first-logon.log`） |
| `cleanup-report.json` | 首登清理 | `DesktopOpsFirstLogon` 自清理报告（含已移除的 unattend.xml 与 jobId） |
| `deploy-plans\` | `deploy --plan` | 部署计划 JSON |
| `deploy\` | 部署 | 配置包 staging（按 planId） |
| `pe-builds\` | `pe build` | 构建计划与报告 |
| `pe-boot\` | `pe boot` | 引导注册状态、计划、报告 |
| `jobs\` | 部署作业 | `job.json`、`deploy-plan.json` |
| `unattend\<时间戳>\` | 向导导出 | `unattend.xml`、差异、生成报告、外置首登脚本 |
| `credentials\<名字>.bin` | `vm-credential.ps1` | DPAPI 加密的远程凭据（CurrentUser） |

目标机一侧（被远程配置/部署的机器）：`C:\ProgramData\DesktopOps\state\p4b\backup`（回滚原点）、`C:\ProgramData\DesktopOps\state\p4b\offline-mount`、`oem-inventory.json`、`C:\ProgramData\DesktopOps\debloat\`（去臃肿脚本与结果）、PE 暂存 `C:\DesktopOpsPE`、PE 内结果 `X:\DesktopOps`。

## 4. 一条部署请求怎么走

```text
界面/CLI 参数
   ↓
Core 校验与规则评估（DeployRuleCatalog、清单阈值、确认串）
   ↓
Infrastructure 生成计划并落盘（deploy-plans\*.json / pe-builds / jobs）
   ↓  —— 到这里为止都是 dry-run，零写入 ——
用户显式放行（--allow-mutations + 确认串 + 必要时 --approve）
   ↓
Infrastructure 执行（IProcessRunner → DISM / reg / secedit / bcdboot …）
   ↓
证据与报告（deploy-result.json / report.json / report.html / JSONL 日志）
```

## 5. 远程能力（remote / WinRM）到底算不算“远程控制工具”

算一部分，但**不是**本工具对用户承诺的主功能。

- 定位：DesktopOps 面向用户的主线是**本地单机重装**。
- 仓库里另有一套 WinRM 远程执行底座（`IRemoteExecutor` → `WinRmRemoteExecutor`），用于 VM 集成测试和编排：`remote ping/collect/snapshot/appx/run-plan/cleanup/debloat/configure/rollback`。
- 它的安全边界：目标必须显式指定（`--target` 或 `DESKTOPOPS_VM_HOST`），**没有默认目标**，且拒绝 `localhost`、`.`, `127.0.0.1`, `::1`、本机名与本机 IP；一次只允许一台目标机；凭据走 DPAPI（CurrentUser）且明文只在本地子进程解密。
- 修改开发机 WinRM 客户端配置（TrustedHosts、认证方式）属于环境红线，工具不自动改。

所以 README 的表述是“本地重装工具，不是远程控制工具”，同时仓库结构里如实列出 `remote` 与 `WinRM`——两者指的是同一件事的两面：**远程能力存在，但只在显式指定目标时工作，不面向“帮别人装系统”的场景。**

## 6. 现状与占位（别把它们当成已完成）

| 组件 | 现状 |
|---|---|
| `DesktopOps.Agent` | 骨架：只输出版本与阶段提示，尚未承担 WinPE/首登执行 |
| `DesktopOps.Plugins` | 占位工程，无实际源码/加载逻辑 |
| MSIX 打包 | 当前仓库无 MSIX 工程；发布为解包自包含 |

## 6.1 新系统首登与部署后自动安装

```text
PE 部署末期（D09/D12）
  ├─ 把自包含 App 复制到新系统 C:\Program Files\DesktopOps\
  ├─ 写 C:\ProgramData\DesktopOps\post-deploy.json（已选软件 ID 快照）
  ├─ 写 C:\Windows\Setup\Scripts\DesktopOps\desktopops-postdeploy.xml（UTF-16 一次性登录任务）
  └─ unattend specialize 执行 schtasks /create /xml 注册任务 DesktopOpsPostDeploy
        ↓ 新系统首次交互登录（延迟约 12 秒）
DesktopOps.App.exe --route software --post-deploy
  ├─ 启动即删除自身任务 DesktopOpsPostDeploy（自删，避免重复触发）
  ├─ 创建公共桌面 + 公共开始菜单快捷方式「DesktopOps Assistant」
  ├─ 打开「软件安装」页，读取 post-deploy.json 并弹出确认框
  └─ 用户确认 → 按快照安装软件 → 删除 post-deploy.json → 记录 software.postdeploy.* 日志
```

- 任务 XML 必须用 UTF-16（带 BOM）写入，`schtasks /create /xml` 在 Win11 26H1 才会正常解析；相关内容在 `DesktopOps.Infrastructure/Deployment/PostDeployMarker.cs`、`PostDeployPayloadInstaller.cs`、`UnattendGenerator.cs`。
- 首登系统任务 `DesktopOpsFirstLogon` 在同一阶段执行 AppX 删除、系统优化默认组与自清理，结束后写 `debloat\appx-summary.json`、`optimize\summary.json`、`cleanup-report.json`。
- App 必须自包含发布（不含运行时依赖），否则纯净系统会因缺少 .NET Desktop Runtime 无法启动，任务与 `post-deploy.json` 也不会被清理。

## 7. 测试布局

| 工程 | 说明 |
|---|---|
| `tests/DesktopOps.Core.Tests` | 核心逻辑、规则、确认串、清单模型、主题守卫与取色黄金向量 |
| `tests/DesktopOps.Infrastructure.Tests` | 基础设施与脚本生成；DI/路径/日志等；个别“需虚拟机”用例默认排除 |
| `tests/DesktopOps.Integration.Tests` | WinRM 远程集成测试，按 `Tier=L1/L2/L3` 分级，默认被 `TestSettings.local.json` 门控 Skip |

测试与打包的细节见 [contributing.md](contributing.md)；测试报告与证据在 `docs/testing/`。
