# DesktopOps 开发环境引导（Phase 0 / P1 / P2 / P3 / P4-A / P4-B）

本文档面向「零环境」Windows 开发机：没有 git、没有 dotnet CLI、可能完全离线。
Phase 0 交付环境引导、解决方案骨架与本文档；P1 加入 Core 编排与 DISM 封装；P2 加入：

1. 启动自检：9 项环境探测（管理员、系统版本、磁盘、缓存/日志目录、DISM 等），执行页展示结果并可重跑。
2. 实时日志 UI：结构化日志实时进入日志页（上限 2000 条，自动滚动可关闭），同时写入 JSONL 文件。
3. 镜像源获取：本地文件 / SMB(UNC) / HTTP(S) 三类源，地址可配置，不硬编码任何站点；
   SHA256 校验、HTTP Range 断点续传、本地断点续传、按 SHA256 去重缓存。
4. 镜像索引：通过 DISM `Get-WimInfo` 枚举缓存 WIM/ESD 的索引并展示元数据。
5. 镜像向导前两步：“配置镜像源”“选择映像索引”；获取与校验只读，不写系统盘。

P3 加入（本次交付）：

6. 向导第 3–7 步：账户（含空用户名→Administrator、允许空密码）、设备名、加域（可选，默认跳过）、
   静态网络（可选，默认跳过，含 6 类 DNS 来源）、生成与审阅（XML 预览 + 节点级差异 + 执行计划）。
7. unattend.xml 生成：windowsPE / specialize / oobeSystem 三阶段；答案文件模板由代码生成，数据全部来自向导。
8. 离线注册表 hive 注入：`reg load/add/unload` 全部经 `IProcessRunner`，默认干跑，
   真实写入需显式放开双闸门并经 UI 二次确认；执行前自动备份配置单元。
9. 新手 / 专家模式：持久化到 `settings.json`；第 5/6 步切换模式即时重载页面。
10. 文案资源字典：`Strings/StepStrings.xaml` 等 6 个字典；命名占位符 `{Name}` 由
    `StringResources.Format` 按出现顺序替换（不使用 `string.Format`，避免 FormatException）。

P4-A 加入（本次交付）：

11. WinRM 远程执行底座：`IRemoteExecutor` 可 mock；目标守卫拒绝空/localhost/本机名/本机 IP；
    超时、瞬时失败重试（认证失败与超时不重试）、结构化结果（`##DESKTOPOPS_BEGIN##` 标记回传）。
12. DPAPI 凭据：`scripts/vm-credential.ps1` 登记（CurrentUser 范围），CLI 只在本地子进程内解密；
    凭据不落仓库、不进日志与报告。
13. CLI 远程命令：`remote ping|collect|snapshot|run-plan|cleanup`；run-plan 支持 `--dry-run`、
    JSON journal 断点续跑（强杀进程后重跑跳过已完成 Step）。
14. 远程执行测试底座：L1 只读 / L2 可逆写入（幂等 + 断点续跑）/ L3 仅计划 Skip；
    `TestSettings.local.json` 门控（默认关闭）；逐次调用证据采集到 `docs/testing/artifacts/<时间戳>/`；
    `scripts/test-report.ps1` 自动生成 `docs/testing/P4-A-test-report.md`。
15. VM 实测：L1 7/7、L2 4/4 通过，L3 3 例按约定 Skip；详见 `docs/testing/P4-A-test-report.md`。

P4-B 加入（本次交付）：

16. 在线后配置 Step 体系：baseline 18 步（B00 审计快照 / B01 备份 / B10 策略审阅 / B11 安全基线 secedit /
    B20 区域语言 / B21 时区 / B30 NTP / B40-B41 隐私遥测 / B50-B51 开始布局与默认关联 / B60 电源休眠 /
    B70 Windows Update 策略 / B88 OEM 清点 / B90-B93 复核、差异、报告、归档），full profile 追加软件/驱动/可选
    功能/OEM 卸载（未批准时整体 Skip）；rollback profile 9 步（RB-*）消费 B01 备份还原。
17. 三重闸门：CLI 强制 `--dry-run` 或 `--allow-mutations` 二选一；红线步骤（secedit 实写、驱动注入、卸载类）
    需逐条 `--approve <stepId>`；dry-run 使用 `-dryrun` journal 通道与实跑隔离。
18. 清单驱动：`manifests/p4b/*.yaml`（安全基线/区域/时间/隐私/布局/关联/电源/更新/功能/软件/驱动/OEM），
    策略不写死在代码；secedit INF 由清单生成供人工审阅。
19. 报告：`remote configure --evidence <dir>` 输出 report.json（camelCase）+ 中文 report.html + 逐次调用记录
    与 journal；目标机备份/回滚原点位于 `C:\ProgramData\DesktopOps\state\p4b\backup`。
20. VM 实测：L1 2/2 通过（dry-run 零写入、红线门控零调用），L2 通过（实写→强杀续跑→幂等→回滚→快照还原）；
    详见 `docs/testing/P4-B-test-report.md`。

> P2 不包含：ISO 挂载与 `.swm` 拆分镜像、分区/格式化/部署、驱动注入、MSIX 打包。
> DISM 变更操作默认阻断，只有在显式传入 `DryRun=false` 且 `AllowMutatingOperations=true` 时才可能执行。
>
> P3 不包含：分区/格式化/镜像应用/驱动注入/WinRE 处理、在线后配置与软件安装、DPAPI 凭据持久化、MSIX。
> 注册表注入默认干跑；P3 仍不会向系统盘写入任何镜像内容。
>
> P4-A 不包含：在线后配置、软件/驱动安装、应用远程 UI、任何破坏性步骤（分区/格式化/Apply-Image/BCD/WinRE
> 仍只做计划与 dry-run，真实执行留待 P4-C 逐条确认）。
>
> P4-B 不包含：软件/驱动/可选功能/OEM 卸载的实装执行（本轮仅计划 + dry-run + 红线门控，实装需逐条批准）、
> 应用远程 UI、任何破坏性步骤（分区/格式化/Apply-Image/BCD/WinRE 仍只做计划与 dry-run，真实执行留待 P4-C）。

---

## 1. 机器要求

| 项 | 要求 | 说明 |
|---|---|---|
| 操作系统 | Windows 10 22H2（19045）或 Windows 11 x64 | 目标框架 `net10.0-windows10.0.22621.0` |
| PowerShell | 5.1（系统自带） | 脚本只使用 5.1 兼容语法 |
| 权限 | 管理员 | bootstrap 会自提权；安装 SDK / 开发者模式需要 |
| 网络 | 首次在线准备一次，或提供离线载荷 | 离线模式见第 4 节 |
| Visual Studio | 可选（P0–P2 构建不依赖） | MSIX 打包、XAML 设计器需要 VS2026 工作负载 |
| git | 不需要 | 所有脚本与构建不依赖 git |

仓库使用以下固定版本：

- .NET SDK：10.0（`global.json`，rollForward = latestFeature）
- Windows App SDK：2.7.0（`Directory.Packages.props`）
- UI：WinUI 3，解包模式（`WindowsPackageType=None`），WinAppSDK 自包含（`WindowsAppSDKSelfContained=true`）
- 目标框架：`net10.0-windows10.0.22621.0`，语言版本 C# 14
- 测试：xUnit 2.9.3、FluentAssertions 7.2.0、Moq 4.18.4

---

## 2. 在线引导（推荐首次使用）

在仓库根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1
```

脚本行为：

1. 检测 WinPE，若处于 WinPE 直接中止（bootstrap 仅用于开发机）。
2. 非管理员时以 UAC 自提权重启。
3. 创建 `artifacts\logs\bootstrap-<时间戳>.log` 转录日志。
4. 检测并安装 .NET 10 SDK：
   - 优先 `winget install Microsoft.DotNet.SDK.10`；
   - 失败时回退到官方 `https://dot.net/v1/dotnet-install.ps1`（-Channel 10.0）。
5. 启用开发人员模式（`AllowDevelopmentWithoutDevLicense=1`），已启用则跳过。
6. 检测 Visual Studio 2026（vswhere，18.x）；未安装时标记「需人工」，不自动安装。
7. 确保 `packages\NuGetOffline`、`packages\NuGetCache` 存在；校验仓库 `nuget.config`。
8. 可选安装 git（仅 `-InstallGit` 时）。
9. 输出结果表与汇总，退出码见第 7 节。

常用参数：

```powershell
# 离线模式
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1 -Offline

# 追加内网 NuGet 镜像
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1 -NuGetSource https://nuget.example.local/v3/index.json

# 可选安装 Git
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1 -InstallGit

# 预览将执行的动作（不修改系统）
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1 -WhatIf
```

幂等性：重复执行时每一项显示「已存在 / 已安装 / 已跳过」；不会重复安装已有组件。
「需人工」项不会中断其他步骤，但会使脚本退出码为 2。
非管理员启动时，脚本会自提权并等待子进程结束，父进程透传子进程退出码。

---

## 3. Visual Studio 2026（可选）

P0–P2 的解包构建已通过 .NET SDK 验证，**不要求安装 VS**。
如需 XAML 设计器或后续的 MSIX 打包，请安装 Visual Studio 2026，并勾选：

- 工作负载：**Windows 应用程序开发**（Windows application development）
- 建议包含组件：Windows App SDK C# 模板、Windows 11 SDK

bootstrap 只检测、不自动安装 VS，原因：

- VS 18.x 的 winget 包 ID 与工作负载组件 ID 会随版本变化，离线自动安装不可靠；
- 安装体积大、耗时长，应由运维人员确认。

安装完成后重新运行 bootstrap，应显示「[已存在] Visual Studio 2026」。

> 主程序清单声明了 `requireAdministrator`。从 VS 调试启动时会弹 UAC，这是预期行为。

---

## 4. 离线引导

离线模式要求 `packages/` 目录包含以下载荷（均为可选/按需）：

```text
packages/
  dotnet/
    dotnet-sdk-10.x-win-x64.exe        # 或 .msi（必需，除非目标机已装 SDK 10）
  NuGetOffline/
    *.nupkg                            # 本地 NuGet 源（与 NuGetCache 二选一或同时准备）
  NuGetCache/                          # 推荐：globalPackagesFolder 缓存（首次在线 restore 生成）
  git/
    Git-2.x-64-bit.exe                 # 仅 -InstallGit 时需要
```

### 4.1 在联网机准备离线载荷

1. 在联网机克隆/复制本仓库（文件夹方式即可，无需 git）。
2. 执行在线引导并至少成功构建一次：

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1
   dotnet build DesktopOps.sln -c Debug
   dotnet test DesktopOps.sln -c Debug --no-build
   ```

3. 首次 restore 会把包缓存写入仓库内的 `packages\NuGetCache`（由 `nuget.config` 指定），
   并生成各工程的 `packages.lock.json`。
4. 同时把 .NET 10 SDK 安装包（`dotnet-sdk-10.x-win-x64.exe`）放入 `packages\dotnet\`。
5. 将整个仓库目录（包含 `packages\NuGetCache`、锁文件、`packages\dotnet`）复制到离线机。

> 也可用 `dotnet restore` 产出的 `*.nupkg` 收集到 `packages\NuGetOffline`，作为显式本地源。

### 4.2 离线机执行

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1 -Offline
dotnet restore DesktopOps.sln --locked-mode
dotnet build DesktopOps.sln -c Debug --no-restore
```

说明：

- `-Offline` 不会访问任何网络；缺少载荷时输出「需人工」并给出缺失路径。
- `--locked-mode` 依赖已提交/复制的 `packages.lock.json`，可保证离线版本可复现。
- 若本地缓存完整，NuGet 不会发起网络请求；若缺少包，会明确报出包名与版本。
- `packages\NuGetOffline` 为空且缓存也为空时，bootstrap 会提示「需人工」。

---

## 5. NuGet 配置

仓库根 `nuget.config`：

- `globalPackagesFolder = packages\NuGetCache`：缓存随仓库走，便于整体复制到离线机。
- 源：`DesktopOps-Offline`（本地文件夹）+ `nuget.org`。
- `-NuGetSource <url>` 会新增/更新 `internal-mirror` 源，适合内网镜像。

企业代理环境下，如 nuget.org 不可达：

1. 使用 `-NuGetSource` 指向内部镜像；或
2. 先在联网机完成 restore，将 `packages\NuGetCache` 与锁文件带到离线机。

---

## 6. 构建与运行验证

```powershell
dotnet --list-sdks
dotnet build DesktopOps.sln -c Debug
```

> 本仓库已完成实测：.NET SDK 10.0.404 + Windows App SDK 2.7.0，
> 使用本地空源执行 `dotnet restore --locked-mode --source packages/NuGetOffline`
> 后 `dotnet build --no-restore`，结果为 0 警告、0 错误；
> P3 完成后单元测试共 209 个全部通过（Core 162 / Infrastructure 47），
> 另有 1 个「需虚拟机」集成用例默认排除（`--filter "Category!=需虚拟机"`）；
> P4-A 完成后单元测试共 272 个全部通过（Core 162 / Infrastructure 110），
> 集成测试共 14 例按门控执行（7 L1 + 4 L2 + 3 L3 占位 Skip）；
> P4-B 完成后单元测试共 308 个全部通过（Core 162 / Infrastructure 146），
> P4-B 集成用例 3 例（2 L1 + 1 L2）在 VM 实测通过，详见 `docs/testing/P4-B-test-report.md`。
> 生成的 `DesktopOps.App.exe` 可启动，执行/日志/镜像向导导航正常。
>
> 界面验证分两部分：
> 1. 本机为普通用户且 UAC 不允许提权，使用临时 asInvoker 诊断构建完成点击级验证；
>    测试后已恢复 `requireAdministrator` 并重新构建（最终产物均为管理员清单）。
> 2. 在 Windows 10 22H2（Build 19045）虚拟机上以 Administrator 高完整性令牌完成管理员态实测：
>    启动自检 9/9 通过；真实镜像 `C:\Recovery\WindowsRE\winre.wim`（712.4 MB）获取成功，
>    二次获取按 SHA256 去重命中缓存；DISM `Get-WimInfo` 读取到 1 个索引；
>    界面侧“执行/日志/镜像向导”三页与向导两步（获取→选索引）全部验证通过。
>    共用的测试程序、压缩包、解压副本、缓存对象与测试日志已在验证后从虚拟机删除。

预期结果：

- 8 个工程全部编译成功：应用与库 6 个，加上 `DesktopOps.Core.Tests`、`DesktopOps.Infrastructure.Tests`。
- 主程序输出目录（RID 构建）大致为：

  ```text
  src\DesktopOps.App\bin\Debug\net10.0-windows10.0.22621.0\win-x64\DesktopOps.App.exe
  ```

- 双击 `DesktopOps.App.exe` 会触发 UAC，随后显示 `DesktopOps Assistant` 主窗口；
  NavigationView 左侧包含“执行”“日志”“镜像向导”三个页面。
- WinAppSDK 使用自包含模式：无需安装 Windows App Runtime；
  但 .NET 运行时为框架依赖，运行机器需 .NET 10 运行时（本仓库发布阶段再切换为完全自包含）。

运行全部测试：

```powershell
dotnet test DesktopOps.sln -c Debug
```

命令行骨架：

```powershell
src\DesktopOps.Cli\bin\Debug\net10.0-windows10.0.22621.0\DesktopOps.Cli.exe
src\DesktopOps.Agent\bin\Debug\net10.0-windows10.0.22621.0\DesktopOps.Agent.exe
```

二者当前只输出版本与阶段提示，业务命令在后续阶段实现。

### 6.1 P2 功能与路径

| 项 | 位置 / 规则 |
|---|---|
| 镜像缓存 | `C:\ProgramData\DesktopOps\cache\images`，按 SHA256 存放于 `objects\<sha256>\<文件名>` |
| 结构化日志 | `C:\ProgramData\DesktopOps\logs\desktopops-yyyyMMdd.jsonl`，界面实时同步 |
| 本地源 | 绝对路径（如 `D:\images\install.wim`）；相对路径与 UNC 会被拒绝 |
| SMB 源 | `\\server\share\...`；使用当前 Windows 身份，不保存共享凭据 |
| HTTP 源 | `http(s)://...`；匿名下载，URL 禁止包含用户名/密码，支持 Range 续传 |
| SHA256 | 可选填写期望值（64 位十六进制）；不匹配立即失败，不覆盖已有对象 |
| 断点续传 | HTTP 使用 `Range`/`If-Range`；本地/SMB 依据长度与修改时间续传；取消后保留断点 |
| 去重 | 相同 SHA256 直接复用缓存，不重复复制/下载 |
| 镜像索引 | 仅读取缓存文件的 WIM/ESD 索引；ISO 与 `.swm` 明确提示暂不支持 |

向导第 1 步会显示脱敏后的来源与哈希；返回第 1 步时若会话中已有镜像，会恢复“镜像已就绪”状态；
修改源类型、地址或期望哈希会清空会话中的已获取镜像，需要重新获取。
镜像获取与索引读取均不触碰系统分区。

### 6.2 P3 功能与规则

| 项 | 位置 / 规则 |
|---|---|
| 第 3 步 账户 | 用户名 ≤20 字符并过滤 `" / \ [ ] : ; | = , + * ? < >`；**留空→Administrator**（specialize `RunSynchronous` 执行 `net user Administrator /active:yes`）；密码**允许为空**（空→不生成 Password 节点；非空→`PlainText=false` + UTF-16LE Base64）；可勾选加入管理员组 |
| 第 4 步 设备名 | 15 字符上限并过滤非法字符；随机名（`*`）与加域互斥，同时开启会被校验器拦截 |
| 第 5 步 加域（默认跳过） | 两种方式：djoin 离线（默认，计划中列出 `djoin /provision` + `requestODJ`，blob 由运维执行）或在线 specialize `UnattendedJoin`；开启后显示信任关系风险提示；保持「改名先于加域」的节点顺序断言 |
| 第 6 步 网络（默认跳过） | 静态 IPv4：MAC 规范化为 `AA-BB-CC-DD-EE-FF`，IP/掩码走 `TCPIP`，网关用 `0.0.0.0/0` 路由 + NextHop；**DNS 走 `FirstLogonCommands` 兜底**（首选/备选顺序保持） |
| DNS 来源 | 6 项：自动获取（DHCP）/ 阿里云 / 腾讯云 / CNNIC / 谷歌 / 自定义；清单 `manifests/dns-presets.json`，未知或非法预设被忽略，不内置任何第三方站点地址于代码 |
| 第 7 步 生成与审阅 | `UnattendBuilder` 生成三阶段答案文件；`UnattendDiff` 输出节点级「新增/删除/修改（旧值→新值）」；预览默认将 Password/Value 遮蔽为 `******`，勾选「显示密码明文」才还原；`InjectionPlanBuilder` 在执行计划中标注每步的写入位置；`FirstLogonCommands/CommandLine` 受 Windows schema 1024 字符上限约束，超长的 `-EncodedCommand` 脚本自动外置为 `desktopops-firstlogon-NNN.ps1`（绝对路径 `C:\Windows\Setup\Scripts\DesktopOps\`），unattend 只写短 `powershell.exe -File` 命令 |
| 校验器 | 短路聚合：账户/设备名/加域/网络各段问题以内联 `Err.*` 文案展示；校验失败不生成、不导出 |
| 导出 | `C:\ProgramData\DesktopOps\unattend\<yyyyMMdd-HHmmss>\`：`unattend.xml`（UTF-8 无 BOM）、`preview.diff.txt`、`generation-report.json`（`secretsRedacted=true`，不含任何密码）、`scripts\`（外置首登脚本，UTF-8 BOM）；导出后 `icacls` 收紧为 Administrators + SYSTEM；部署时外置脚本经暂存目录 `firstlogon\` 由 PE 预读并落到目标系统 `W:\Windows\Setup\Scripts\DesktopOps\` |
| 离线注册表注入 | 清单 `manifests/registry/*.json` 驱动（REG_SZ/DWORD/QWORD，键路径禁止前导反斜杠与 `..`）；默认干跑双闸门（`DryRun=true` / `AllowMutating=false`）；真实执行前备份 hive 到 `<盘根>\DesktopOpsBackup\<时间戳>`；`reg load/add/unload` 全部经 `IProcessRunner` 并记录退出码 |
| 模式持久化 | 新手/专家写入 `settings.json`；第 5/6 步切换模式会重载当前页 |
| 文案资源 | `Strings/` 下 6 个字典；`StepStrings.xaml` 36 键为冻结键（逐字测试守护）；资源串使用 `{Name}` 命名占位符，由 `StringResources.Format` 按占位符首次出现顺序替换参数 |

#### P3 手动验证步骤（建议在管理员态虚拟机中进行）

1. 以管理员运行构建产物，进入「镜像向导」，确认步骤条 1–7 与模式切换正常。
2. 第 3 步：用户名留空、密码留空 → 第 7 步预览应**不含** Password 节点，且 specialize 中出现
   `RunSynchronous` 启用 Administrator；填写自定义用户 + 非空密码 → Password 为 Base64、`PlainText=false`；
   预览默认显示 `******`，勾选「显示密码明文」后可见原文。
3. 第 4 步：勾选随机名，再到第 5 步开启加域 → 第 7 步生成应被校验器拦截；
   关闭加域或改用确定名称后可正常生成。
4. 第 5 步开启加域（djoin 默认）：执行计划应列出 `djoin /provision` 与 `requestODJ` 及风险提示；
   切到在线模式：预览中出现 specialize `UnattendedJoin`，且 `Shell-Setup`（改名）节点位于其前。
5. 第 6 步开启静态 IP 并选择 DNS 预设：执行计划出现 `TCPIP` 与 `FirstLogonCommands`；
   输入非法掩码或跨网段网关 → 内联 `Err.*` 文案。
6. 第 7 步连续生成两次（中间改一个选项）：差异区应出现「新增/删除/修改（旧值→新值）」；
   导出后检查目录内 3 个文件存在，`unattend.xml` 权限仅 Administrators + SYSTEM。
7. 离线注入：填写一个存在的离线 Windows 目录（如挂载映像的解压目录或测试副本），
   先「生成注入脚本（干跑）」核对脚本，再经二次确认执行；检查 `DesktopOpsBackup` 备份目录与 hive 键值。
8. 需虚拟机集成用例：

   ```powershell
   $env:DESKTOPOPS_VM_OFFLINE_WINDOWS = 'X:\Windows'   # 离线映像解压目录
   dotnet test tests\DesktopOps.Infrastructure.Tests -c Debug --filter "Category=需虚拟机"
   ```

### 6.3 解包发布（P2 起支持）

```powershell
dotnet publish src\DesktopOps.App\DesktopOps.App.csproj -c Release
```

- 发布形态：解包（`WindowsPackageType=None`），WinAppSDK 自包含、.NET 运行时框架依赖，
  目标机器需安装 .NET 10 运行时。
- **已知问题与仓库内修复**：WinAppSDK 2.7 的 `dotnet publish` 会漏拷应用自身的 XBF 与
  `DesktopOps.App.pri`，缺失时解包应用启动即崩溃（异常码 0xC000027B）。
  `DesktopOps.App.csproj` 已加入 `CopyWinUIResourcesToPublish` 目标，在 `Publish` 之后
  从 `$(TargetDir)` 补齐这些文件；该目标不影响 `dotnet build` 与单元测试。
- 发布后自检：发布目录中应存在 `DesktopOps.App.exe`、`DesktopOps.App.pri`、
  `App.xbf`、`MainWindow.xbf` 与 `Views\*.xbf`，以及 WinAppSDK 运行时文件。

### 6.4 P4-A 远程执行与测试（VM 实测）

| 项 | 位置 / 规则 |
|---|---|
| 远程执行 | `IRemoteExecutor`（`WinRmRemoteExecutor`：本地 `powershell -EncodedCommand` → `New-PSSession`/`Invoke-Command`）；目标必须显式指定（`--target` 或 `DESKTOPOPS_VM_HOST`），拒绝 localhost/本机名/本机 IP |
| 凭据 | `scripts\vm-credential.ps1 -Name vm` 登记到 `C:\ProgramData\DesktopOps\credentials\<name>.bin`（DPAPI CurrentUser）；解密只发生在本地 PowerShell 子进程内，脚本全文与日志不含密码 |
| CLI 命令 | `DesktopOps.Cli remote ping / collect / snapshot --out / run-plan --plan [--journal] [--dry-run] / cleanup --run-id` |
| 断点续跑 | `JournaledExecutionRunner` + JSON journal（Succeeded 跳过、attempts 累加、失败即停）；强杀进程后重跑自动跳过已完成 Step |
| 测试分级 | `[Trait("Tier","L1/L2/L3")]`；L1 只读（7）、L2 可逆写入含幂等与断点续跑（4）、L3 破坏性仅计划占位（3，Skip） |
| 门控 | `tests\TestSettings.local.json`（`VmEnabled=true` + `VmHost` + `CredentialName`，可被同名环境变量覆盖）；未启用时全部 Skip |
| 证据 | `docs\testing\artifacts\<yyyyMMdd-HHmmss>\`：`env.json`、`cases.jsonl`、`commands.jsonl`、`calls\<case>-NNN.json`（脚本全文+结果，已脱敏审计） |
| 报告 | `powershell -File scripts\test-report.ps1` 生成 `docs\testing\P4-A-test-report.md`（汇总/明细/复现命令/修复记录） |

运行（需先具备 VM、WinRM 已启用、凭据已登记、客户端 TrustedHosts 已配置——属红线变更，须人工批准）：

```powershell
dotnet test tests\DesktopOps.Integration.Tests --filter "Tier=L1"
dotnet test tests\DesktopOps.Integration.Tests --filter "Tier=L2"
powershell -File scripts\test-report.ps1
```

VM 实测注意（已写入测试报告）：WinRM 会话内 PowerShell registry provider 写入不持久（须用
`reg.exe`）；`Get-Content` 返回的字符串带 ETS 属性，经 `ConvertTo-Json` 会变成 `{value,...}`
对象（须用 `[IO.File]::ReadAllLines` 等 .NET API）。L2/L3 清理命令：`remote cleanup --target <host> --run-id <id>`。

### 6.5 P4-B 在线后配置（VM 实测）

| 项 | 位置 / 规则 |
| --- | --- |
| CLI 命令 | `DesktopOps.Cli remote configure --target <host> --profile baseline\|full\|rollback (--dry-run \| --allow-mutations) [--approve <stepId>] [--only <ids>] [--journal-dir <dir>] [--evidence <dir>]`；`remote rollback --target <host> --allow-mutations` |
| 三重闸门 | ① `--dry-run` 与 `--allow-mutations` 互斥且必须显式二选一；② 红线步骤须 `--approve`（支持 ID 前缀，如 `--approve B80-`）；③ 未批准步骤 Skipped 且零远程调用 |
| dry-run 通道 | planId 追加 `-dryrun`（≤64 字符截断），与实跑 journal 隔离；B90 复核在 dry-run 下将 WouldChange 视为演练预期，真实模式 WouldChange 判漂移 |
| 步骤清单 | baseline 18 步：B00 快照 / B01 备份 / B10 策略审阅 / B11 secedit / B20 区域语言 / B21 时区 / B30 NTP / B40-B41 隐私 / B50-B51 布局与关联 / B60 电源 / B70 WU 策略 / B88 OEM 清点 / B90 复核 / B91 差异 / B92 报告 / B93 归档；full 追加 B71/B72/B80-/B81/B85-/B86-/B89（本轮仅计划+dry-run）；rollback 9 步 RB-* |
| 清单 | `manifests/p4b/*.yaml` 驱动全部策略；secedit INF 由 `security-baseline.yaml` 生成（ASCII 模板，目标机转 UTF-16 LE）；LGPO 不内置 |
| 备份/回滚 | 目标机 `C:\ProgramData\DesktopOps\state\p4b\backup`（secedit-before.inf、defaultapps-before.xml、reg\*.reg、LayoutModification.xml、state.json）；`remote rollback` 逐项还原 |
| 幂等 | 每步先探针比较现状：conformant → Add-Skip；B01 backup-exists 复用首次备份；B90 探针仅重放 journal 中 Succeeded 步骤 |
| 证据 | `--evidence <dir>`：report.json（camelCase）+ report.html（中文）+ calls\<NNN>-<step>.json（脚本哈希、退出码、changes/skipped/verified）+ journal |
| 实测注意 | secedit `/configure` 合法区域为 SECURITYPOLICY/GROUP_MGMT/USER_RIGHTS/REGKEYS/FILESTORE/SERVICES（`AUDITSYSTEM` 非法，审计策略由 SECURITYPOLICY 覆盖）；PS 5.1 `$ErrorActionPreference='Stop'` 下原生命令 stderr 会变终止错误，脚本统一走 `Invoke-Capture` 包装 |

---

## 7. 退出码（bootstrap）

| 退出码 | 含义 |
|---|---|
| 0 | 全部就绪 |
| 2 | 存在「需人工」项（不阻塞解包构建，例如 VS 未安装） |
| 3 | 存在安装/配置失败项 |
| 1 | 脚本异常终止（查看日志） |

日志位置：`artifacts\logs\bootstrap-<时间戳>.log`。

---

## 8. 故障排查

| 现象 | 处理 |
|---|---|
| 提示无法加载脚本 / 执行策略 | 使用 `powershell -ExecutionPolicy Bypass -File ...` |
| UAC 被取消 | 重新执行脚本，接受 UAC |
| winget 不可用或安装失败 | 脚本会回退官方 `dotnet-install.ps1`；仍失败时手动安装 .NET 10 SDK |
| 安装 SDK 后仍提示未找到 | 关闭并重开终端；或重跑 bootstrap |
| NuGet 还原超时 / 证书错误 | 使用 `-NuGetSource` 指向内网镜像，或使用离线缓存 |
| Visual Studio 显示「需人工」 | P0–P2 解包构建不受影响；需要 MSIX/设计器时安装 VS 工作负载 |
| 端口/代理导致 `dot.net` 下载失败 | 手动下载 SDK 安装包放入 `packages\dotnet` 后使用 `-Offline` |
| 长路径导致构建异常 | 项目路径尽量短；仓库已启用 `longPathAware`，系统仍需允许长路径 |
| 构建被 Defender 拖慢 | 建议将仓库目录加入构建白名单（由运维自行决定，bootstrap 不修改安全设置） |

---

## 9. Phase 0 / P1 / P2 边界与已知限制

- bootstrap **检测** Visual Studio 2026 但不自动安装；MSIX 打包工程未纳入 P0–P2。
- Windows App SDK 运行时不做系统级安装：应用采用 `WindowsAppSDKSelfContained`，
  发布与运行不依赖系统运行时。
- 未对离线安装包做哈希校验（计划在后续阶段加入 packages 清单与 SHA256 校验）。
  离线载荷只应从官方渠道获取，并在复制前核对哈希。
- P1 已加入 Core 编排、结构化日志、`IProcessRunner`、DISM 封装与单元测试。
- P2 已加入启动自检、实时日志 UI、镜像源获取（SHA256/续传/去重）与 WIM/ESD 索引读取；
  镜像源完全由用户输入，不内置任何第三方下载站点。
- P2 仅支持完整 WIM/ESD：ISO 挂载、`.swm` 拆分镜像、ESD 加密内容处理均未实现。
- 索引读取通过 DISM `Get-WimInfo`，需要管理员权限；最终清单为 `requireAdministrator`。
- DISM 的 `Add-Driver` / `Add-Package` 默认只生成 dry-run 计划；
  变更必须在调用处显式设置 `DryRun=false` 且 `AllowMutatingOperations=true`。
  测试只使用 mock 进程执行器，未对真实 WIM、挂载镜像或本机系统执行 DISM 变更。
- 分区、格式化、覆盖写入、部署、驱动注入等破坏性/系统级能力尚未实现；
  实施前必须先输出计划与影响面，确认后才会落地。
- 应用清单强制管理员权限；非管理员环境无法直接启动主程序。
- 本机为普通用户且 UAC 不允许当前用户提权，本机界面验证使用过临时 asInvoker 诊断构建；
  该改动未保留，仓库清单与最终产物均为 requireAdministrator。
  管理员态行为已在 Windows 10 22H2 虚拟机（Administrator）实测通过，见第 6 节。
- WinAppSDK 2.7 解包发布存在 XBF/PRI 漏拷问题，仓库已用 csproj 目标修复（见 6.3）；
  若手工复制发布目录或更换 SDK 版本，需重新核对发布产物清单。
- P3 已加入 unattend.xml 生成/审阅/导出与离线注册表注入；仍不包含分区、格式化、镜像应用、
  驱动注入、WinRE/恢复分区处理、在线后配置与软件安装。
- 离线注册表注入默认干跑；真实写入必须 `DryRun=false` 且 `AllowMutating=true`，并在 UI 二次确认。
  测试只使用 mock 进程执行器；真实注入用例标记为「需虚拟机」，默认不运行。
- 域账号密码仅存在于向导会话内存与导出的 `unattend.xml`（Windows 应答文件规范要求明文节点），
  导出目录已收紧 ACL；预览、差异、报告与日志均已脱敏。DPAPI 持久化尚未实现（P4 计划）。
- djoin 离线模式只生成计划与校验，`djoin /provision` 与 `requestODJ` 需运维在域环境中执行，
  工具不代管域凭据的持久化。
- P4-A 已加入 WinRM 远程执行、DPAPI 凭据、CLI 远程命令与分级集成测试；
  破坏性步骤（分区/格式化/Apply-Image/BCD/WinRE）仍只做计划与 dry-run，真实执行留待 P4-C。
- 远程测试默认关闭（`TestSettings.local.json` 未启用时 Skip）；客户端 `TrustedHosts`
  属环境红线变更，须经人工批准后配置，工具不自动修改 WinRM 客户端设置。
- 一次只允许操作一台 VM；所有远程命令必须显式指定目标主机；测试证据目录已审计，
  不含明文凭据（历史证据中 `Password:null` 为序列化对象空值）。
- P4-B 已加入在线后配置（安全基线/区域/时间/隐私/布局/关联/电源/WU 策略）的 dry-run 与实写路径
  （实写仅限经批准的 baseline 18 步）；软件/驱动/可选功能/OEM 卸载本轮仅计划 + dry-run，
  实装执行留待逐条批准。
- secedit 实写会立即改变目标机账户策略（密码长度/复杂度/锁定）与审核策略，仅应在经批准的目标机执行；
  `remote rollback` 可还原至 B01 备份的原点，但不会撤销已写入的注册表以外副作用（如服务重启）。

