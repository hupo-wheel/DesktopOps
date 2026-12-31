# 贡献与开发环境指南

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下文简写为“管理员（非终末地）”。

## 1. 开发机要求

| 项 | 要求 |
|---|---|
| 系统 | Windows 10 1809（Build 17763）或更高 / Windows 11，x64 |
| PowerShell | 5.1（系统自带即可，脚本只写 5.1 兼容语法） |
| 权限 | 管理员（Windows 系统权限，非终末地）；`bootstrap.ps1` 会自动提权 |
| .NET SDK | 10.0 系列（`global.json`：`10.0.100`，`rollForward: latestFeature`） |
| Visual Studio | 可选；要 XAML 设计器或 MSIX 时才需要 VS 2026 + “Windows 应用程序开发”工作负载 |
| git | 不需要；所有脚本与构建都不依赖 git |
| 网络 | 首次在线准备一次，或提前备好 `packages\` 离线载荷 |

## 2. 环境引导 `scripts/bootstrap.ps1`

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1
```

它会按顺序做：检测是否在 WinPE（在就直接退出）→ 非管理员（Windows 系统权限，非终末地）则自提权重启 → 开转录日志 → 装 .NET 10 SDK（先 winget，失败回退官方 `dotnet-install.ps1`）→ 启用开发人员模式 → 检测 VS 2026（只检测不安装）→ 准备 `packages\NuGetOffline`、`packages\NuGetCache` 并检查 `nuget.config` → 可选装 git → 打印结果表。

### 2.1 参数

| 参数 | 作用 |
|---|---|
| `-Offline` | 完全离线：不访问任何网络，只从 `packages\` 取载荷 |
| `-PackagesRoot <目录>` | 覆盖离线载荷目录（默认仓库下 `packages`） |
| `-NuGetSource <url>` | 追加/更新 `nuget.config` 里的 `internal-mirror` 源（内网镜像） |
| `-InstallGit` | 顺带安装 Git（在线走 winget，离线取 `packages\git\Git-*.exe`） |
| `-LogDir <目录>` | 日志目录（默认 `artifacts\logs`） |
| `-WhatIf` | 只打印将执行的动作，不改系统（脚本支持 `SupportsShouldProcess`） |

### 2.2 退出码与日志

| 退出码 | 含义 |
|---|---|
| 0 | 全部就绪 |
| 2 | 存在「需人工」项（不阻塞构建，例如没装 VS）；UAC 取消也返回 2；WinPE 中止同样返回 2 |
| 3 | 存在安装/配置失败项 |
| 1 | 脚本异常终止（看日志） |

日志：`artifacts\logs\bootstrap-<yyyyMMdd-HHmmss>.log`。脚本幂等，可反复跑。

### 2.3 离线载荷怎么准备

在联网机上跑一次引导并至少构建一次，然后复制整个仓库到离线机，确保包含：

```text
packages/
  dotnet/dotnet-sdk-10.x-win-x64.exe    # 或 .msi
  NuGetOffline/*.nupkg                  # 或
  NuGetCache/                           # 推荐：完整包缓存
  git/Git-2.x-64-bit.exe                # 仅 -InstallGit 需要
```

离线机执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1 -Offline
dotnet restore DesktopOps.sln --locked-mode
dotnet build DesktopOps.sln -c Debug --no-restore
```

细节（NuGet 配置、企业代理）见 [README-ENVIRONMENT.md](../README-ENVIRONMENT.md)。

## 3. 构建与运行

```powershell
dotnet build DesktopOps.sln -c Debug
dotnet test  DesktopOps.sln -c Debug   # 默认只跑单元测试；VM 集成测试会全部 Skip，不会连离线 VM

# 启动界面（会弹 UAC，需要管理员——Windows 系统权限，非终末地）
src\DesktopOps.App\bin\Debug\net10.0-windows10.0.22621.0\win-x64\DesktopOps.App.exe

# 命令行
src\DesktopOps.Cli\bin\Debug\net10.0-windows10.0.22621.0\DesktopOps.Cli.exe help
```

> 注意：CNG 真实弹窗（`ForceHighProtection`，仅 manual 人工模式）和实际 BCD 消费只在**打好快照的一次性 VM**里手测（见 [testing/README.md](testing/README.md) 第 11 节）；auto 自动模式的静默签名与非交互路径由无交互单测覆盖，并在完整重装 VM 回归中验证；开发宿主机只做构建与无交互单测，不要在宿主机上真签真部署。

发布（解包、WinAppSDK 自包含）：

```powershell
dotnet publish src\DesktopOps.App\DesktopOps.App.csproj -c Release
```

发布目录应包含 `DesktopOps.App.exe`、`DesktopOps.App.pri`、`App.xbf`、`MainWindow.xbf`、`Views\*.xbf` 等；缺了会启动即崩（`0xC000027B`）。`DesktopOps.App.csproj` 里的 `CopyWinUIResourcesToPublish` 目标负责补齐。

## 4. 测试

| 测试工程 | 内容 | 运行条件 |
|---|---|---|
| `tests/DesktopOps.Core.Tests` | 领域逻辑、清单解析、主题守卫、确认串、`BCDSIG-v1` 信封编解码/验签、日志脱敏等 | 直接跑 |
| `tests/DesktopOps.Infrastructure.Tests` | DISM 封装、注册表、脚本生成、CNG 建钥策略/信任锚/一次性消费账本、计划绑定与阶段链、日志脱敏治理等 | 直接跑；个别标“需虚拟机”用例默认排除，可用 `--filter "Category=需虚拟机"` 单独跑（需环境变量 `DESKTOPOPS_VM_OFFLINE_WINDOWS` 指向离线映像解压目录） |
| `tests/DesktopOps.App.Tests` | App 无 UI 逻辑：关窗协调器（5 秒超时/异常仍关闭/重入）、软件安装 ViewModel 目录不可用状态等 | 直接跑 |
| `tests/DesktopOps.Cli.Tests` | CLI 参数解析、`Program.RunAsync` 退出码（含 `deploy bcd-authorize` 缺参/缺文件/probe 计划）、帮助输出；Console 集合串行 | 直接跑 |
| `tests/DesktopOps.Integration.Tests` | 远程 VM 集成 tester：L1 只读、L2 可逆写入、L3 仅计划 Skip | **默认全部 Skip**；只有同时启用 VM 设置且显式设置 `DESKTOPOPS_RUN_VM_TESTS=1` 才会连 VM |

改了软件清单、`download.type: api` 解析或安装计划排序时，至少跑 `dotnet test tests\DesktopOps.Infrastructure.Tests\DesktopOps.Infrastructure.Tests.csproj --filter "FullyQualifiedName~Software"` 与 `dotnet test tests\DesktopOps.App.Tests\DesktopOps.App.Tests.csproj --filter "FullyQualifiedName~SoftwareInstall"`；涉及新增/变更 `api` 条目时，再用官方入口做一次真实解析/下载核对（临时脚本放 `%TEMP%`，验证后删除，不入库）。

### 4.1 启用 VM 集成测试（默认不连 VM）

> 安全前提：只对**一次性、已打好快照**的测试 VM 启用；出问题就还原快照。开发宿主机或日常使用的电脑不要作为目标。

1. 复制配置样例：

   ```powershell
   Copy-Item tests/TestSettings.sample.json tests/TestSettings.local.json
   ```

   `TestSettings.local.json` 不入库。字段：`VmEnabled`、`VmHost`、`VmPort`、`CredentialName`。环境变量优先于文件：

   | 环境变量 | 含义 |
   |---|---|
   | `DESKTOPOPS_TESTSETTINGS__VMENABLED` | `true` 启用 VM 用例（仍不够，还必须设置下面这个显式开关） |
   | `DESKTOPOPS_RUN_VM_TESTS` | **必须为 `1`** 才真正执行 VM 集成测试；否则即使配置了 VM 也全部 Skip（避免普通 `dotnet test` 意外连离线 VM 卡住） |
   | `DESKTOPOPS_VM_HOST` | 目标主机（必填，无默认值） |
   | `DESKTOPOPS_VM_PORT` | WinRM 端口，默认 5985 |
   | `DESKTOPOPS_VM_CREDENTIAL` | 凭据名，默认 `vm` |

2. 登记凭据（交互式，明文不落盘）：

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\vm-credential.ps1 -Name vm
   ```

   写到哪里、怎么加密见 [security.md](security.md) 第 5.1 节。

3. 目标机需开启 WinRM；开发机 `TrustedHosts` 属于环境红线，**工具不会自动改**，需人工确认后自行配置。同一时间只允许一台 VM，且先确认快照已打好、VM 已开机。

```powershell
# 仅当一次性快照 VM 已开机且明确要跑 VM 用例时：
$env:DESKTOPOPS_RUN_VM_TESTS = '1'
dotnet test tests\DesktopOps.Integration.Tests --filter "Tier=L1"
dotnet test tests\DesktopOps.Integration.Tests --filter "Tier=L2"
```

不设置 `DESKTOPOPS_RUN_VM_TESTS=1` 时，`dotnet test DesktopOps.sln` 里的 VM 用例会显示 Skip 并提示“请先确认一次性 VM 已开机并打好快照”。

### 4.2 BCD 签名与 CNG 交互手测（只在 VM）

manual 模式的 `ForceHighProtection` 弹窗、首次建钥（Windows 安全中心要求设置/确认密钥保护密码）、后续签发输入密码并允许、取消不发信封、manual 非交互会话失败关闭，以及真实 PE 消费账本等无法用无交互单测可靠覆盖，必须在一次性快照 VM 里按 [testing/CNG-BCD-approval-vm-checklist.md](testing/CNG-BCD-approval-vm-checklist.md) 手测并留档。auto 模式使用独立自动机器密钥（`DesktopOps-BcdApproval-Auto-v1`，`UIPolicy=null`）静默签发，不弹 CNG 窗口、无需密码；单测覆盖自动/人工建钥策略、信任锚隔离、非交互签发与验签、账本与阶段逻辑，完整重装回归见 [testing/Full-Reinstall-Win10-Win11-test-report.md](testing/Full-Reinstall-Win10-Win11-test-report.md)。

### 4.3 测试证据与报告

每次运行会在 `docs\testing\artifacts\<yyyyMMdd-HHmmss>\` 生成 `env.json`、`cases.jsonl`、`commands.jsonl`、`calls\`。生成汇总报告：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\test-report.ps1
```

| 参数 | 默认 | 说明 |
|---|---|---|
| `-ArtifactsRoot` | `docs\testing\artifacts` 下最新目录 | 指定证据目录 |
| `-OutputPath` | `docs\testing\P4-A-test-report.md` | 报告输出路径 |

报告内容：汇总表、用例明细、失败原因、复现命令、证据文件说明。

### 4.4 完整重装回归夹具

`scripts/vm-full-reinstall.ps1` 封装了 VMware 快照 VM 上的完整重装回归（`-Action preflight|wizard|collect|restore|all`），guest 侧脚本位于 `scripts/vm-full-reinstall/`，使用 DPAPI 凭据、vmcli 截图与快照回滚；执行前先确认 VM 为一次性快照并遵守宿主 WinRM/防火墙/TrustedHosts 红线。完整测试报告见 [testing/Full-Reinstall-Win10-Win11-test-report.md](testing/Full-Reinstall-Win10-Win11-test-report.md)，回归清单见 [testing/README.md](testing/README.md) 第 10 节。

## 5. 打包 `scripts/package.ps1`

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\package.ps1
```

三步：`dotnet publish`（win-x64 自包含输出到 `artifacts\dist\DesktopOps-Portable-win-x64\`）→ 7-Zip 压成 `DesktopOps-Portable-win-x64.zip` → Inno Setup 编出 `DesktopOps-Setup-win-x64.exe`。

| 参数 | 默认 | 说明 |
|---|---|---|
| `-Configuration` | `Release` | 构建配置 |
| `-Version` | `202612201740 beta` | 显示版本；若以 `yyyyMMddHHmm` 开头会自动算出 `FileVersion` |
| `-FileVersion` | 空 | 显式指定版本号（`Version` 不是时间戳格式时必填） |
| `-SevenZip` | `C:\Program Files\7-Zip\7z.exe` | 7-Zip 路径 |
| `-Iscc` | 自动探测 | Inno Setup 6/7 的 `ISCC.exe` 路径 |

依赖：7-Zip、Inno Setup 6 或 7。安装器的安装目录 `{autopf}\DesktopOps`、强制管理员（Windows 系统权限，非终末地）、允许 x64、创建开始菜单图标与可选桌面图标。

注意：

- `DesktopOps.App` 必须以**自包含**方式发布（`DesktopOps.App.csproj` 的 `<SelfContained>true</SelfContained>` + `WindowsAppSDKSelfContained=true`）。纯净 Windows 没有 .NET Desktop Runtime 10，框架依赖包会让部署后首登任务弹出「You must install .NET Desktop Runtime」而无法打开软件安装页。
- 发布目录同时包含 PE 注入用的单文件 CLI：`payload\DesktopOps.Cli.exe`（目标 `PublishPePayload` 自动发布）；打包 PE WIM 与部署后自动安装都依赖它和 App 载荷，改打包流程时别漏掉。
- 生成的便携包解压即可运行；安装包会写入开始菜单/桌面快捷方式与卸载项，两者都无需预先安装 .NET 运行时。

### 5.1 发布到 GitHub Release

仓库版本命名沿用时间戳：`yyyyMMddHHmm beta`，Tag 为 `yyyyMMddHHmm-beta`（例如 `202612252347-beta`），Release 以 `main` 分支为基础并上传两个产物：

```powershell
# 1) 确认 main 已包含要发布的提交（dev 领先时先合并/快进）
git switch main
git merge --ff-only dev

# 2) 构建测试 + 打包（版本号取当前时间，示例）
$v = (Get-Date).ToString('yyyyMMddHHmm')
powershell -ExecutionPolicy Bypass -File .\scripts\package.ps1 -Version "$v beta"
# 产物：artifacts\dist\DesktopOps-Portable-win-x64.zip、artifacts\dist\DesktopOps-Setup-win-x64.exe

# 3) 打 Tag 并推送 main、dev 与 Tag
git tag "$v-beta" main
git push origin main dev "$v-beta"

# 4) 创建 Release 并上传两个资产（gh CLI 或 GitHub REST API 均可）
gh release create "$v-beta" `
  artifacts\dist\DesktopOps-Setup-win-x64.exe `
  artifacts\dist\DesktopOps-Portable-win-x64.zip `
  --target main --title "$v beta" --notes "变更说明"
```

Release 附件只放自己构建的便携包与安装包，**不要**附带 FirPE、Windows 镜像或任何厂商版权软件（见 [pe-firpe.md](pe-firpe.md) 的合规提醒）。

## 6. 代码与文档约定

- 分层：`App`（UI）/ `Core`（领域与编排）/ `Infrastructure`（系统调用）/ `Plugins` / `Agent` / `Cli`。UI 只用 WinUI 3。
- 所有 DISM、pnputil、reg、secedit、bcdedit 等外部命令必须走 `IProcessRunner` 抽象，便于 mock 与记录退出码；内置 Python 运行时同样经 `IProcessRunner` 启动，系统清理脚本内部的 `pnputil`/PowerShell 调用必须通过受控 subprocess 捕获退出码与输出并汇总为 JSON 结果。
- 策略、软件、驱动、OEM 等内容一律写进 `manifests/`，不要在代码里写死；字段说明见 [manifests-schema.md](manifests-schema.md)。
- 每个步骤要幂等、可重入、支持 dry-run；破坏性操作要有二次确认与回滚说明。
- 凭据走 DPAPI，日志与报告先脱敏后落盘/输出（统一走 `LogRedactor`；不要绕开 `StructuredLogger` 或白名单直接写日志文件，`LogWriteSourceGovernanceTests` 会拦截）；不内置或下载任何厂商版权软件与驱动。
- BCD 覆盖授权只接受 CNG 签名的 `BCDSIG-v1` 信封；不要重新引入固定口令、公开默认私钥/公钥或绕过验签的分支；auto 模式使用独立自动机器密钥 `DesktopOps-BcdApproval-Auto-v1`（`MachineKey`、`Signing`、`ExportPolicy=None`、`UIPolicy=null`）与 `bcd-trust-auto-v1.pub`，manual 模式保留 `DesktopOps-BcdApproval-v1` + `ForceHighProtection` 与 `bcd-trust-v1.pub`，两套隔离；建钥参数改动要同步单测断言与 [security.md](security.md)。
- 改了界面资源/主题，跑一遍 `Ui/ThemeGuardTests` 等守卫测试；设计约束见 [design-system.md](design-system.md)。
- 改了 HTTP/优化清单，跑 `optimize check` 与 `optimize audit`。
- 软件清单约定：分类只按用途（`category` 与阶段名去掉 `P<n> ` 前缀后一致、`group` 为二级分类、同阶段 `order` 不重复），`phase` 只能 0–6 且开发工具 `phase == 6`、默认不勾选；互斥候选项用 `selectionGroup`（`music-player` / `video-editor` / `input-method`），跨分类依赖交给计划器做依赖先行拓扑排序并输出“依赖延后”告警，不要在清单加载阶段禁止；`download.type: api` 只写官方 HTTPS 入口、`headers` 模板与 `extractRegex`，站点逻辑不进代码、不把完整签名 URL 写进日志/测试/文档；改清单同步更新 `SoftwareCatalogTests` 的分类不变量与总览断言、[manifests-schema.md](manifests-schema.md) 与 [support-matrix.md](support-matrix.md)。
- 每阶段至少保证 `dotnet build` 零错误、核心逻辑有单元测试。

## 7. 提 Issue / PR 时附上什么

**Bug 反馈**请尽量附：

1. 版本号（`DesktopOps.Cli.exe` 启动时会打印；或看 `settings.json`/发布包名）。
2. 操作步骤与期望结果、实际结果。
3. 相关日志：`C:\ProgramData\DesktopOps\logs\desktopops-yyyyMMdd.jsonl` 对应时段的片段（**先检查是否脱敏、别贴密码**）。
4. 命令行退出码与关键输出；若涉及 `--evidence`，附 `report.json` 关键字段。
5. 环境：OS 版本与 Build、是否管理员（Windows 系统权限，非终末地）、虚拟化平台。

**新清单项 / 新策略**请说明：来源、风险等级、`requiresApproval` 是否应为 `true`、回滚方法，并更新对应文档。

文档入口：[README](../README.md) 的文档地图。
