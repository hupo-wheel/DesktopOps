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
| `Deployment/` | 部署规则目录（C/R/P 三组）、确认串构造与校验、`BCDSIG-v1` BCD 授权信封的编码/解析/验签（`BcdApprovalEnvelope`）、部署相关模型 |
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
| `Deployment/` | 部署链执行（宿主机段、WinRE 段、PE 段）、首登脚本构建、计划哈希/校验与授权绑定（`BcdApprovalPlanBinding`）、一次性消费账本（`BcdApprovalConsumptionStore`） |
| `Pe/` | `pe build`、`pe boot`、`pe-guided` 的执行实现与计划/报告落盘 |
| `Images/` | 镜像获取（本地/SMB/HTTP 断点续传与去重）、多源选路编排（探测/评分/历史指标/自动切换，见 `Images/Routing/`）、P2P 下载器（Aria2 Next ED2K/BT + 内置回退） |
| `Configuration/` | P4-B 在线后配置：脚本生成（Apply/Base/Rollback）、计划工厂、报告构建 |
| `Debloat/` | 去臃肿三阶段脚本构建 |
| `Drivers/` | 驱动探测、备份、准备、WU 过滤 |
| `Optimization/` | 优化清单导入/校验/审计 |
| `Immunity/`、`Oem/`、`Software/`、`Cleanup/`、`Tools/` | 免疫占位、OEM 信息、软件目录/安装/本机状态探测（注册表 Uninstall + Appx/MSIX、版本比较、更新与卸载）/下载选路与官方入口动态解析（`download.type: api`：`SoftwareApiDownloadTemplate` 展开 URL/请求头模板、`extractRegex` 提取 HTTPS 直链、首轮候选全失败重解析一次）/依赖先行计划排序、清理清单加载/路径守卫/文件与注册表引擎/清理服务（含 `pythonScript` 经内置 Python 执行）、小工具清单加载/处理器分派/状态探测/内置 Python 运行时（embeddable 解压 + IProcessRunner 子进程执行，同时服务小工具与系统清理）/安装包下载（复用 `DownloadRouteSelector`）/字体修改（移植自 noMeiryoUI）/家目录迁移（常用文件夹在线迁移、配置文件离线迁移与注册表备份恢复） |
| `Remote/` | `WinRmRemoteExecutor` 与结果解析 |
| `SelfCheck/` | 系统事实采集（`WindowsSelfCheckProbe`） |
| `Paths/` | 统一的目录布局 `DesktopOpsPaths` |
| `Settings/` | `settings.json` 读写（损坏/缺失回退默认） |
| `Logging/` | 结构化 JSONL 日志 |
| `Desktop/`、`Fonts/`、`Security/`、`Manifests/`、`Imaging/`、`Execution/`、`Registry/` | 桌面/壁纸采样、字体引导、DPAPI 等安全封装（含 `CngBcdApprovalService` / `BcdTrustAnchorStore` / `FilePermissionLocker`）、清单加载、映像工具、执行器、注册表操作 |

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
| `post-deploy.json` | PE 部署 / App | 部署后首登自动安装快照（已勾选的软件 ID）；安装流程结束且 Failed=0 时由 App 自删，存在失败项（Failed>0）时保留 marker 供 `--route software --post-deploy` 重试 |
| `debloat\`、`optimize\`、`immunity\`、`oem\` | 首登系统任务 | AppX 删除/系统优化等首登结果、脚本与汇总（`*-summary.json`、`first-logon.log`） |
| `cleanup-report.json` | 首登清理 | `DesktopOpsFirstLogon` 自清理报告（含已移除的 unattend.xml 与 jobId） |
| `deploy-plans\` | `deploy --plan` | 部署计划 JSON |
| `deploy\` | 部署 | 配置包 staging（按 planId） |
| `pe-builds\` | `pe build` | 构建计划与报告 |
| `pe-boot\` | `pe boot` | 引导注册状态、计划、报告 |
| `jobs\` | 部署作业 | `job.json`、`deploy-plan.json` |
| `unattend\<时间戳>\` | 向导导出 | `unattend.xml`、差异、生成报告、外置首登脚本 |
| `credentials\<名字>.bin` | `vm-credential.ps1` | DPAPI 加密的远程凭据（CurrentUser） |
| `security\bcd-trust-v1.pub` | CNG BCD 授权签发 | 本机信任公钥（72 字节 CNG ECC P-256 公钥 blob，ACL 仅 Administrators + SYSTEM；私钥在 CNG 机器密钥 `DesktopOps-BcdApproval-v1` 中不可导出） |

目标机一侧（被远程配置/部署的机器）：`C:\ProgramData\DesktopOps\state\p4b\backup`（回滚原点）、`C:\ProgramData\DesktopOps\state\p4b\offline-mount`、`oem-inventory.json`、`C:\ProgramData\DesktopOps\debloat\`（去臃肿脚本与结果）、PE 暂存 `C:\DesktopOpsPE`（含 `security\bcd-trust-v1.pub` 公钥副本与 `deploy-plan.json`）、PE 内结果 `X:\DesktopOps`；BCD 授权消费账本 UEFI 在 ESP `\EFI\DesktopOps\bcd-approval-consumed.json`、Legacy 在目标系统卷 `\DesktopOps\bcd-approval-consumed.json`。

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

## 4.1 人话版：四条关键安全/可靠性流程

这一节用大白话说四件“看不见但很重要”的事：**日志别漏密码、关窗别卡死、BCD 授权别被脚本糊弄、软件清单别把站点和签名写死/写进日志**。每条都先说防什么/怎么走，再给模块和步骤号。

### 4.1.1 日志先脱敏、再落盘

**防什么**：命令输出、异常、URL、脚本日志里可能带密码/token，不能因为“忘了在某处调用脱敏”就写进日志文件或测试证据。

**正常怎么走**：
1. 所有日志从 `StructuredLogger` 出去之前，统一经过 `DesktopOps.Core.Logging.LogRedactor.Redact`；字符串内容走 `RedactText`（XML 密码节点、JSON 凭据字段、`password=`/`token:` 键值、`--password xxx` 裸参数、`https://user:pass@host` 的 userinfo 都会替换成 `<redacted:sha256:...>`），属性里的嵌套字典、`JsonElement` 递归处理；要截断时用 `RedactAndTruncate`，保证“先完整脱敏、再截断”，不会把凭据切一半漏掉。
2. 所有接收器（`JsonLineFileLogSink`、界面日志流、测试/内存接收器）拿到的已经是脱敏副本；`JsonLineFileLogSink` 自身也再兜底一次。
3. 证据落盘：`EvidenceRemoteExecutor` 与测试用 `RecordingRemoteExecutor` 对 `Message`/`StandardOutput`/`StandardError`/`Json` 统一走“先脱敏后截断”，并用 `SemaphoreSlim` 串行写 `calls\*.json` / `commands.jsonl`（避免并发交错）；`ScriptSha256` 保持原样。PE 钩子日志由 `PeGuidedOrchestrator.AppendHookLog` 写前整行脱敏并去换行。
4. 首登 PowerShell 脚本站内也有同样的脱敏函数：`Protect-Log`（Debloat）、`Opt-Log`（Optimize）、`Oem-Log`（OEM）、`Imm-Log`（Immunity），都以 UTF-8 无 BOM 追加。

**出错了会怎样**：脚本日志写失败不再静默 `catch {}`：向 stderr 写纯 ASCII 警告 `log-write-failed: ...`（首登协调器会收进步骤日志）；结果文件写失败把 `result-write-failed: ...` 写进结果 `errors`；优化 `summary.json` 写失败记 `summary-write-failed` 警告。

**怎么自己检查**：
- 看日志/证据里是否还有明文密码或 `token=...`；正常应看到 `<redacted:sha256:...>`；
- 跑源码治理测试 `LogWriteSourceGovernanceTests`（扫描 `src/**/*.cs` 的直接日志文件写入，只允许白名单：`JsonLineFileLogSink`、已脱敏的 `EvidenceRemoteExecutor`、已脱敏的 hook log 等），以及 App 组合根日志器测试（生产必须是 `StructuredLogger`）。

### 4.1.2 关窗有界清理（最多等 5 秒）

**防什么**：关窗口时异步清理卡住、抛异常或与后台初始化/即发即忘日志写入抢资源，导致窗口关不掉或释放后抛错。

**正常怎么走**：
1. `WindowShutdownCoordinator`（纯 C#，App/Services）就是个三态小闸门：`Idle → ShuttingDown → Completed`。第一次关窗先 `args.Cancel = true` 接管，只跑一次清理；清理最多等 **5 秒**（`WaitAsync(_timeout)`），超时就取消清理令牌并继续收尾；清理抛异常也会被记录后继续。
2. 清理结束后 `finally` 里解除事件订阅再调用 `window.Close()`，第二次关窗直接放行；重入关闭在完成前一律 Cancel，不会重复跑清理。
3. `App.xaml.cs`（MainWindow）和 `PostLogonWaitWindow.cs` 都改走 `AppWindow.Closing` + 协调器；`PostLogonWaitWindow` 的计时器在清理开始前先停。
4. `AppServices.ShutdownAsync` / `Dispose` 都做了幂等守卫（只执行一次）；持有一个 `ShutdownRequested` 取消令牌，关窗时先取消启动初始化，再等它有界结束后释放服务，避免初始化和 Dispose 打架；`CacheCleanupService.Clear` 放到 `Task.Run` 不堵 UI 线程；`JsonLineFileLogSink.Dispose` 与 `BundledPythonRuntime.Dispose` 补了“已释放后写入静默丢弃”的保护，防止即发即忘的日志调用在释放后炸掉。

**出错了会怎样**：清理超时或异常 → 窗口仍然会关闭（不会无限卡住），超时的清理任务异常被观察到不会变成未处理异常；系统外部强制关机/重启不保证触发窗口 `Closing`，这是 Windows 的边界。

**怎么自己检查**：`tests/DesktopOps.App.Tests/WindowShutdownCoordinatorTests.cs` 覆盖“首次取消、只清理一次、超时仍关闭、异常仍关闭、重入不重复关闭”；VM 里手测点关闭按钮应在 ≤5 秒内退出，日志无未处理异常。

### 4.1.3 PE 里 BCD 签名信封从签发到消费的路线图

**防什么**：阻塞脚本/自动化用公开固定口令自动确认“覆盖 BCD”，并阻止同一授权被换计划/换作业重放；详见 [security.md](security.md) 2.2。

**正常怎么走**（按阶段号）：
1. **主机端签发**：`deploy bcd-authorize --plan <计划>`、`pe-guided prepare --mode auto` 或 App 自动准备/注册（`PrepareAsync` / `RegisterBootAsync` 的 `TryAuthorizeStagedPlanAsync`）→ `CngBcdApprovalService` 按模式选择密钥：`auto` 使用 `DesktopOps-BcdApproval-Auto-v1`（`Unattended`：`UIPolicy=null`、无弹窗、无密码，信任锚 `security\bcd-trust-auto-v1.pub`，签发有效期上限 45 分钟），`manual` 使用 `DesktopOps-BcdApproval-v1`（`ForceHighProtection` 弹窗、私钥不可导出，信任锚 `security\bcd-trust-v1.pub`，上限 10 分钟）→ 生成 `BCDSIG-v1...` 信封，绑定 `planSha256` / `jobId` / 磁盘 / 分区 / `bootMode` / nonce / 有效期；公钥写到 `%ProgramData%\DesktopOps\security\`，再复制到暂存 `<staging>\security\` 并收紧 ACL 为 Administrators + SYSTEM；两套密钥与信任锚隔离。auto 锚放宽到 45 分钟不是放松授权：信封仍是一次性、计划绑定，且这段时间机器上没有人能干预，太短只会让无人值守链在 PE 载入途中自锁。
2. **进入 PE 前/早期（D08 之前）验签**：`PeGuidedOrchestrator.RunAsync` 加载计划后、进入任何盘符/阶段前，从计划目录固定相对路径按模式读信任公钥（auto 只认 `bcd-trust-auto-v1.pub`，manual 只认 `bcd-trust-v1.pub`；拒绝重解析点、尺寸不对、非 P-256），用 `BcdApprovalEnvelope.Verify` 完整验签（keyId → 签名 → 按信任锚的有效期上限 → 时间 → 计划上下文）；`auto` 读计划固化信封，`manual` 由人粘贴信封（最多 3 次）。同时 `DeployStageExecutor` 的 **G03.preflight-tokens** 独立再做一次纵深验签，结论缓存给 D06 和后续步骤。必须在 D08 之前做完，是因为若目标系统盘就是当前 C:，暂存目录会在 D08 被格式化，不能等到 D10 才读暂存里的公钥。
2b. **计划书容灾副本必须跟签名同步**：prepare 之后、注册引导时才 CNG 签发的 `bcdApproval` 只回写主暂存目录，而 PE 侧 `PeGuidedPlanStore.FindPlanFile` 会同时看到系统盘暂存目录与介质卷容灾副本（枚举顺序按卷可用空间降序，数据盘常排在系统盘前）。因此 `TryAuthorizeStagedPlanAsync` 写盘后必须再刷一次容灾副本（`RefreshPlanReserveCopyAsync`），并且副本要连 `firstlogon\` 首登脚本一起复制，否则 PE 要么命中没有信封的旧计划、要么在暂存自检处缺文件；`FindPlanFile` 同时改为在全部命中里取**最后写入时间最新**的一份，避免任何一份陈旧副本抢先。
3. **应用映像之后（D09c 之后、D09e/D10 之前）写一次性账本**：**D09d.bcd-approval-consume** 调 `BcdApprovalConsumptionStore.Consume` 原子写入 `S:\EFI\DesktopOps\bcd-approval-consumed.json`（UEFI，ESP 从 D03 分配、D09e 只删 `EFI\Microsoft\Boot\BCD` 及日志，不删此目录）或 `W:\DesktopOps\bcd-approval-consumed.json`（Legacy 目标系统卷，D09 应用后可用）。同一 job+plan 中断重试幂等；跨 job/plan 重放拒绝；账本写失败立即阻断，**D09e.clear-esp-bcd 与 D10.bcdboot 都不会执行**。
4. **真正改引导**：D09e 清旧 ESP BCD → D10 `bcdboot` 重建 → D11/D12；成功后收尾清 bootsequence 沿用已消费记录，不二次索要授权。

**出错了会怎样**：验签失败/过期/篡改/旧口令/信任公钥缺失或被换成重解析点 → 在 G03 或编排器直接 Guard（退出码 2），不进入部署链；账本写失败或重放 → D09d 阻断，不碰 BCD；全部 fail-closed，不降级为静态口令。

**怎么自己检查**：`deploy-result.json` 看 G03/D06 消息（“主确认串与 BCD 签名授权信封均校验通过（keyId=...，有效期至 ...）”）和 `D09d.bcd-approval-consume` 消息；主机端看暂存 `security\bcd-trust-auto-v1.pub`（auto）或 `security\bcd-trust-v1.pub`（manual，72 字节）与 `deploy-plan.json` 的 `bcdApproval.token`（v2）或 `bcdToken`（v1 auto）；单测见 `BcdApprovalEnvelopeTests`、`BcdApprovalSecurityTests`、`DeployStageExecutorTests`、`PeGuidedTests`。

### 4.1.4 软件清单怎么分类、怎么排、怎么取直链

**防什么**：把分类、排序和站点差异写死在代码里会越改越乱；官方直链带时效签名（`auth_key` 约 60 秒过期）直接用静态 URL 会 403，把带签名的完整地址写进日志又会泄露下载凭据。

**正常怎么走**：
1. **清单分类只看用途**：`manifests/software/catalog.yaml` 的 `phases[]` 为 P0 运行库 / P1 影音与创作 / P2 办公与 AI / P3 日常桌面应用 / P4 游戏与娱乐 / P5 网络实验（eNSP）/ P6 开发工具（`phase` 取值 0–6；开发工具 `isDeveloperTool: true` 必须 `phase == 6` 且默认不勾选）；每个条目的 `category` 与阶段名一致，`group` 为二级分类，同阶段内 `order` 不重复。互斥候选用 `selectionGroup` 表达（`music-player` 听歌二选一、`video-editor` 必剪 / 剪映专业版二选一、`input-method` 微信 / 千问 / 豆包输入法三选一）：界面勾选其一自动取消同组其它已选项，计划器对同组同时勾选多项直接判无效。
2. **计划按依赖先行拓扑排序**：`SoftwarePlanner` 先展开 `autoSelectWith` 与 `dependsOn`（含随带项），再以 `OrderedItems()`（阶段 + order）下标为优先级做稳定 Kahn 排序——入度为 0 的先入优先队列，被依赖项必然排到依赖者之前（例如选 `haiyu` 得到 `haiyu → python → uv → ww-climanager`）；存在“依赖项 phase 大于自身 phase”的跨分类依赖时输出 `依赖延后：…` 告警。无跨分类依赖时顺序与清单序完全一致，清单加载不再禁止依赖位于更晚分类（`RequireRelationsPhaseOrder` 已删除）。
3. **下载解析分派**：`SoftwarePackageDownloader` 只处理 `githubRelease` / `direct` / `api` 三类。`api` 走 `ResolveApiAsync`：用同一组 `DateTimeOffset.UtcNow` + 新 nonce 展开 `download.url` 与 `download.headers` 值中的模板（`{timestamp}` 秒 / `{timestamp_ms}` 毫秒 / `{nonce}` 16 位小写 hex / `{md5(inner)}` 递归展开后 UTF-8 小写 hex MD5，深度上限 8），按 `method`（GET/POST）与 `body`/`headers` 请求官方入口（20 秒超时、响应体上限 4MB、不主动附带 Cookie），用 `extractRegex` 第 1 个捕获组做 HTML 解码后仅接受 HTTPS 绝对地址（无 userinfo）并按 URI 去重为 `official-<host>` 候选，再交给现有 `IDownloadRouteSelector`、缓存复用与分段下载；`software.download.apiResolved` 日志只记录 `packageId` / 入口 host / 解析出的 host，不记录完整签名 URL/query。
4. **短时效签名重试一次**：外层最多 2 次尝试，仅 `api` 且首轮全部候选失败（`SoftwareDownloadException` / `HttpRequestException` / `IOException` / `UnauthorizedAccessException`）时重新解析并重试一次，仍失败才抛出；`direct` / `githubRelease` 行为不变。
5. **接线**：`SoftwareInstallService.DownloadPackageAsync` 对 `githubrelease` / `direct` / `api` 三类调用下载器；`SoftwareItemViewModel.NeedsDownload` 包含 `api`（卡片显示“下载”按钮）；`IsAutoInstallable` 仍按 `install.kind` 判断（`trae` / `trae-cn` 的 `api` + `exe` 可参与自动安装，`manualDownload` 条目只由用户点击安装）。

**出错了会怎样**：模板非法在加载清单时 fail-closed（未知占位符、未闭合 `{md5(`、`headers` 含 CR/LF 或 `Host` / `Content-Length` 等，整份清单拒绝加载）；入口非 2xx、超时、无匹配或只给出非 HTTPS 地址均抛 `SoftwareDownloadException` 并带入口 host；候选全部失败时不会留下半截文件。

**怎么自己检查**：`tests/DesktopOps.Infrastructure.Tests/Software/SoftwareCatalogTests.cs`（分类不变量、api 校验正反例）、`SoftwareApiDownloadTemplateTests.cs`（模板展开与毫秒时间戳）、`SoftwareDownloadAndInstallTests.cs`（API GET/POST/模板签名/请求头模板/超时/重解析重试/安装服务接线）。

## 5. 远程能力（remote / WinRM）到底算不算“远程控制工具”

算一部分，但**不是**本工具对用户承诺的主功能。

- 定位：DesktopOps 面向用户的主线是**本地单机重装**。
- 仓库里另有一套 WinRM 远程执行底座（`IRemoteExecutor` → `WinRmRemoteExecutor`），用于 VM 集成测试和编排：`remote ping/collect/snapshot/appx/run-plan/cleanup/debloat/configure/rollback`。
- 它的安全边界：目标必须显式指定（`--target` 或 `DESKTOPOPS_VM_HOST`），**没有默认目标**，且拒绝 `localhost`、`.`, `127.0.0.1`, `::1`、本机名与本机 IP；一次只允许一台目标机；凭据走 DPAPI（CurrentUser）且明文只在本地子进程解密。
- 修改开发机 WinRM 客户端配置（TrustedHosts、认证方式）属于环境红线，工具不自动改。

所以 README 的表述是“本地重装工具，不是远程控制工具”，同时仓库结构里如实列出 `remote` 与 `WinRM`——两者指的是同一件事的两面：**远程能力存在，但只在显式指定目标时工作，不面向“帮别人装系统”的场景。**

另外，软件清单 P3 `远程控制` 分组里的 TeamViewer / 向日葵 / 网易UU远程只是**用户可选装到本机的第三方软件**（默认不勾选、不互斥，TeamViewer 走 `/S` 静默、另两个走 `manualDownload` 向导），与 DesktopOps 自身的 WinRM 远程执行底座无关。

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
  └─ 用户确认 → 按快照安装软件 → 全部成功（Failed=0）时删除 post-deploy.json（存在失败项则保留 marker 供 `DesktopOps.App.exe --route software --post-deploy` 幂等重试）→ 记录 software.postdeploy.* 日志
```

- 任务 XML 必须用 UTF-16（带 BOM）写入，`schtasks /create /xml` 在 Win11 26H1 才会正常解析；相关内容在 `DesktopOps.Infrastructure/Deployment/PostDeployMarker.cs`、`PostDeployPayloadInstaller.cs`、`UnattendGenerator.cs`。
- 首登系统任务 `DesktopOpsFirstLogon` 在同一阶段执行 AppX 删除、系统优化默认组与自清理，结束后写 `debloat\appx-summary.json`、`optimize\summary.json`、`cleanup-report.json`。
- App 必须自包含发布（不含运行时依赖），否则纯净系统会因缺少 .NET Desktop Runtime 无法启动，任务与 `post-deploy.json` 也不会被清理。

## 7. 测试布局

| 工程 | 说明 |
|---|---|
| `tests/DesktopOps.Core.Tests` | 核心逻辑、规则、确认串、`BCDSIG-v1` 信封编解码/验签、清单模型、主题守卫与取色黄金向量 |
| `tests/DesktopOps.Infrastructure.Tests` | 基础设施与脚本生成；CNG 建钥策略/信任锚/消费账本/计划绑定/阶段链；DI/路径/日志脱敏治理与脚本脱敏；个别“需虚拟机”用例默认排除 |
| `tests/DesktopOps.App.Tests` | App 无 UI 逻辑单测（关窗协调器、软件安装 ViewModel 目录不可用状态等） |
| `tests/DesktopOps.Cli.Tests` | CLI 参数解析、退出码与帮助/`bcd-authorize` 边界（串行 Console 集合） |
| `tests/DesktopOps.Integration.Tests` | WinRM 远程集成测试，按 `Tier=L1/L2/L3` 分级；默认全部 Skip，必须同时启用 `VmEnabled` 且显式设置 `DESKTOPOPS_RUN_VM_TESTS=1` 才连 VM（一次性快照 VM） |

测试与打包的细节见 [contributing.md](contributing.md)；测试报告与证据在 `docs/testing/`。
