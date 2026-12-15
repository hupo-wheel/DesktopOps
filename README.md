# DesktopOps Assistant

Windows 本地重装生命周期运维工具：启动自检 → 镜像获取与缓存 → unattend 生成与审阅 → 部署计划（dry-run）→ 部署执行 → 在线后配置（策略/软件/驱动/OEM）→ PE 定制引导。

> **定位与底线**：本工具服务于**本地**系统重装与出厂化运维，不是远程控制或远控工具。远程能力仅用于开发/测试阶段对**显式指定**的目标机执行已批准的运维步骤（一次一台、默认 dry-run）。所有破坏性步骤都有计划、双重闸门与批准链。

## 功能概览

- **启动自检**：管理员权限、系统版本、磁盘空间、缓存/日志目录、DISM 可用性等 9 项探测。
- **镜像管理**：本地/UNC/HTTP(S) 三类源获取安装镜像；SHA256 校验、断点续传、按哈希去重缓存；DISM 读取 WIM/ESD 索引元数据。
- **镜像向导**：账户、设备名、加域、静态网络、DNS 预设 → 生成 `unattend.xml`（windowsPE/specialize/oobeSystem 三阶段）与节点级差异审阅。
- **部署计划（dry-run）**：ISO 挂载校验 → 分区/应用计划 → 计划工件落盘（本机证据，不写目标机）。
- **在线后配置**：安全基线（secedit）、区域/时区/NTP、隐私遥测、开始布局、电源、Windows Update 策略等 Step 体系；清单驱动、幂等、断点续跑、可回滚。
- **PE 定制（P5-A）**：以 FirPE 为源，注入 DesktopOps 引导钩子（onBootFinished 阶段）与载荷到定制 WIM，产出可本地引导的 PE；调用 DISM 读写挂载 + 提交，全程结构化日志与报告。
- **优化目录工具**：Dism++ 数据导入、检查（`optimize` 命令族）。

## 下载与安装

从 [Releases](https://github.com/hupo-wheel/DesktopOps/releases) 获取最新构建（自包含发布，目标机无需预装 .NET 运行时）：

| 产物 | 说明 |
|---|---|
| `DesktopOps-Setup-win-x64.exe` | Inno Setup 安装器：安装到 `Program Files\DesktopOps`，创建开始菜单/桌面快捷方式，附带卸载入口 |
| `DesktopOps-Portable-win-x64.zip` | 便携版：解压后直接运行 `DesktopOps.App.exe`，不写入安装项 |

- 仅支持 Windows 10/11 x64；主程序需**管理员权限**运行。
- 安装器与便携版均不内置任何 Windows/PE 镜像、厂商软件或驱动（由用户自备）。
- 从源码打包：`powershell -ExecutionPolicy Bypass -File .\scripts\package.ps1`（需 7-Zip 与 Inno Setup，产物输出到 `artifacts\dist\`）。

## 技术栈

| 项 | 版本 |
|---|---|
| 语言/框架 | C# 14 / .NET 10（`net10.0-windows10.0.22621.0`） |
| UI | WinUI 3 + Windows App SDK 2.7.0（解包自包含，禁止 WPF/WinForms/WebView2 主界面） |
| MVVM | CommunityToolkit.Mvvm 8.4.1 |
| 清单 | YAML（YamlDotNet 16.3.0），全部策略/软件/驱动/OEM 由 `manifests/*.yaml` 驱动 |
| 测试 | xUnit 2.9.3 + FluentAssertions 7.2.0 + Moq 4.18.4 |

## 仓库结构

```text
src/
  DesktopOps.App            WinUI 3 交互界面
  DesktopOps.Core           领域模型与编排
  DesktopOps.Infrastructure 系统调用（进程/DISM/注册表/WinRM/PE 构建）
  DesktopOps.Plugins        provider 扩展
  DesktopOps.Agent          代理进程
  DesktopOps.Cli            命令行（remote / image / deploy / pe / optimize）
manifests/                  全部清单（p4b、p4c、pe、oem、optimize…）
scripts/                    bootstrap、打包、测试报告、凭据登记
tests/                      单元与集成测试
docs/testing/               测试报告与证据
```

## 快速开始

```powershell
# 1. 环境引导（自动安装 .NET 10 SDK、开发人员模式；离线用 -Offline）
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1

# 2. 构建与测试
dotnet build DesktopOps.sln
dotnet test DesktopOps.sln

# 3. 运行界面（需管理员）
src\DesktopOps.App\bin\Debug\net10.0-windows10.0.22621.0\win-x64\DesktopOps.App.exe
```

详细的环境要求、离线引导、发布与故障排查见 [README-ENVIRONMENT.md](README-ENVIRONMENT.md)。

### 安全模型（默认拒绝）

- 所有系统调用经 `IProcessRunner` 抽象：可 mock、有日志、有退出码。
- DISM/注册表等**变更默认阻断**：需显式 `DryRun=false` 且 `AllowMutatingOperations=true` 双闸门。
- CLI 变更命令强制 `--dry-run` 与 `--allow-mutations` 二选一；红线步骤（secedit 实写、驱动注入、卸载类）需逐条 `--approve <id>`。
- 每个 Step 幂等、可重入、有回滚说明；工具不自动回滚。
- 凭据经 DPAPI（CurrentUser）加密存储，解密只发生在本地子进程；日志与报告全程脱敏。
- 主程序清单 `requireAdministrator`。

## PE 定制与第三方合规（重要）

`pe build` 命令支持对 **FirPE** ISO 做钩子注入定制：

1. **PE 镜像源由用户自行合法获取**：仓库不内置、不下载任何 PE 镜像、Windows 镜像、厂商软件或驱动。
2. 本仓库的 PE 定制实现基于 FirPE 公开的脚本钩子机制（`pecmd.ini` 内置 hook 阶段约定）进行适配，**与 FirPE 项目无官方关联**。
3. 定制产物（含 FirPE 组件的 WIM）**不得随本仓库或 Release 分发**；如需分发，须自行遵守 FirPE 的授权条款（LPL 2.0）及其中所含第三方组件的各自许可。
4. 注入的钩子脚本（`manifests/pe/assets/onBootFinished.cmd`）为本仓库自有的纯 ASCII 脚本，遵循 MIT 许可。

**免责声明**：本软件按 MIT 许可「按原样」提供，不附带任何担保。系统重装与运维操作可能导致数据丢失或设备不可用，请在虚拟机或可回滚的硬件上充分验证后再用于生产；使用风险由使用者自行承担。

## 许可证

[MIT](LICENSE)
