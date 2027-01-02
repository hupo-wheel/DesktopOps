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
2. **授权**：真实执行必须 `--allow-mutations`，并带上主确认串与 BCD 签名授权信封（`BCDSIG-v1...`）；
3. **批准**：宿主机段/部署段各自按命令要求显式执行（宿主机段需 `--stage host`，PE 内由 `pe-guided` 的 `--auto` 或人工输入完成）。

### 1.4 其它 UI 闸门

- `unattend.xml` 导出、离线注册表注入等界面操作：默认干跑，真实写入需要二次确认；离线注册表注入要求 `DryRun=false` 且 `AllowMutating=true`。
- `debloat`、`drivers backup/prepare/fetch`：同样强制 `--dry-run` 或 `--allow-mutations` 二选一；`drivers fetch` 真实下载还需额外 `--allow-vendor-download`，未在清单钉住 SHA-256 的驱动包不下载并回退备份。
- `pe build`、`pe boot register/unregister`：默认只出计划，`--allow-mutations` 才真正写 WIM 或 BCD。
- 「软件安装」：本机检测只读（注册表 Uninstall + Appx/MSIX、`detect.filePaths` 与联网版本查询）；更新与一键更新需确认后逐个下载安装，不自动重启；卸载前二次确认：常规条目调用 Windows 程序和功能卸载命令或 Appx 卸载通道（`Remove-AppxPackage`），找不到卸载命令时打开「程序和功能」；对清单显式声明 `uninstall`（仅 `pip` / `uvTool` 白名单、包名禁前导短横线）且无注册表/Appx 匹配项的条目，弹窗展示具体命令后通过 `IProcessRunner` 执行 `python -m pip uninstall -y <包名>` 或 `uv tool uninstall <包名>` 并复核结果。Scoop 本体禁止声明自动包卸载，卡片也不显示卸载按钮，手动 `scoop uninstall scoop` 会连带移除全部 Scoop 应用，须由用户自行确认执行。清单加载时交叉校验 `uninstall.packageName` 必须与 `pip install` / `uv tool install` 的包名一致，不一致直接拒绝加载（fail-closed）；纯 `filePaths` 命中且无 `uninstall` 规则的条目，服务层只返回手动卸载提示、不执行任何进程。
- 「系统清理」：进入页面后台只读扫描；界面默认勾选低/中风险项，高风险项不默认勾选且执行前二次确认；CLI 默认 dry-run，`--apply` 才真实执行，`requiresConfirmation` 项必须列入 `--confirm`。清单加载 fail-closed：路径越界、通配符落在受保护路径、命令不在白名单、未知操作类型都会拒绝整份清单；`pythonScript` 仅允许 `manifests/cleanup/scripts/` 下相对 `.py` 路径，缺失内置 Python 运行时即失败，脚本内 `pnputil`/PowerShell 子进程不绕过路径与候选过滤规则。
- 「小工具」处理器：默认 dry-run 只返回计划不改系统；真实执行需显式确认（界面弹窗、CLI `--confirm`）。Python 处理器经 `IProcessRunner` 调用随包 embeddable Python 子进程，脚本仅允许位于 `manifests/tools/scripts/` 内的相对 `.py` 路径。`download-install` 仅接受清单内 HTTPS 固定地址与 SHA256，经加权选路下载校验后才运行安装程序（参数为空为交互向导），安装后自动探测；`link` 仅打开 HTTPS 页面（OldNewExplorer 不代下、成品主题仅跳转 zhutix.com）；`font-changer` 基于 noMeiryoUI（MIT）移植，执行前备份原字体，检测到 MacType 时阻止执行；`profile-relocation` 执行前自动备份注册表（常用文件夹值写入 JSON、完整迁移先 `reg export` ProfileList 键），所有文件复制与注册表写入经 `IProcessRunner`（robocopy / reg），先复制校验再改注册表，禁止迁移当前正在使用的配置文件，目标目录不得与当前家目录/系统目录重叠，原文件默认保留且支持恢复上次迁移。第三方主题/字体修改属高风险，界面与清单均要求二次确认并提示创建还原点。

## 2. 确认串：两把“共鸣密钥”

部署执行前，必须提供两把互相独立的钥匙：一把是四要素主确认串（`DEPLOY-R-*`），一把是 CNG 签名的 BCD 授权信封（`BCDSIG-v1.*`），少一个或对不上就不干活。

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

### 2.2 BCD 签名授权信封（`BCDSIG-v1`）

> **自动 / 人工两种保护模式（2026-12-30 起）**：`auto` 计划使用独立的自动模式机器密钥（`DesktopOps-BcdApproval-Auto-v1`：`MachineKey`、`Signing`、`ExportPolicy=None`、`UIPolicy=null`）直接签名并暂存 `security\bcd-trust-auto-v1.pub`，全程不弹窗、不需要人工输入，适配“全程自动重装”；`manual` 计划继续使用 `DesktopOps-BcdApproval-v1` 与 `ForceHighProtection` 弹窗，信任锚为 `security\bcd-trust-v1.pub`，两套密钥与信任锚隔离。自动模式不再证明“有人在现场”，其安全边界是本机管理员/ACL + 计划绑定 + 45 分钟有效期 + 一次性消费账本；人工模式保留人在场确认。

**这是什么 / 为什么要这样**：方案 R 会清理旧 BCD 并重建引导，属于“覆盖引导”的破坏性操作。过去用的固定口令 `BCD-OVERWRITE-OK` 是公开常量，任何脚本都能直接抄上去自动确认，既不能证明有人在现场，也挡不住复制粘贴。现在改成 **CNG 签名的一次性授权信封**：只有拿着本机 CNG 私钥才能签出有效信封，信封把“这次计划哈希、目标磁盘/分区、作业号、有效期”全绑死，换计划、换盘、过期、换作业都不认。人工模式（`manual` 与手动签发）额外要求签名时必须通过 `ForceHighProtection` 的 Windows 安全中心弹窗确认；自动模式（`auto`）为满足全程自动重装，改用与人工钥隔离的自动机器密钥静默签发（无弹窗、无密码），但信封的验签、计划绑定、短 TTL 与一次性消费账本完全一致。

它代替的是“BCD 覆盖确认串”这一把钥匙，**不再有固定答案**。`--bcd-token` 这个参数名和手动/自动确认流程保留，但值只接受 `BCDSIG-v1...` 信封；任何入口输入旧字面值 `BCD-OVERWRITE-OK` 都会得到迁移错误：`静态口令 BCD-OVERWRITE-OK 已废弃：请使用 CNG 签发的 BCDSIG-v1 签名授权信封（deploy bcd-authorize 签发）。`

#### 2.2.1 正常会发生什么

1. **本机首次签发**（主机端执行 `deploy bcd-authorize --plan <deploy-plan.json> [--out <envelope.txt>]`、`pe-guided prepare --mode auto`，或 App 自动准备/注册引导）：
   - **自动模式（`auto`，默认）**：使用独立机器密钥名 `DesktopOps-BcdApproval-Auto-v1`，KSP `MicrosoftSoftwareKeyStorageProvider`，算法 ECDSA P-256；建钥参数固定为 `MachineKey`、`CngKeyUsages.Signing`、`ExportPolicy=None`（私钥不可导出）、`UIPolicy=null`（无 UI 提示），不传父窗口句柄。签名时直接静默完成，不弹 CNG 窗口、无需密码，在 WinRM/服务/重定向等非交互会话下同样可用。只把公钥写到 `C:\ProgramData\DesktopOps\security\bcd-trust-auto-v1.pub`，并暂存到 `<暂存目录>\security\bcd-trust-auto-v1.pub`。
   - **人工模式（`manual` 与手动签发）**：使用机器密钥 `DesktopOps-BcdApproval-v1`，建钥参数固定为 `MachineKey`、`CngKeyUsages.Signing`、`ExportPolicy=None`、`UIPolicy=ForceHighProtection`（调用方传入主窗口/控制台父窗口句柄）。弹窗真实长什么样（VM 实测）：首次建钥时窗口标题为 `Windows 安全中心`，文案“此应用需要创建加密密钥”，要求输入两次“创建密码/确认密码”并点“确定”；之后每次签名提示“需要凭据 / 若要允许此应用访问你的私钥，请输入密码”，输入刚才设置的密码并点“允许”。点“取消/不允许”即签发失败（退出码 2），不产生信封或部分授权。公钥写到 `C:\ProgramData\DesktopOps\security\bcd-trust-v1.pub`，并暂存到 `<暂存目录>\security\bcd-trust-v1.pub`。密钥保护密码由 CNG 管理，DesktopOps 不保存、不记录。
   - **两种模式共同规则**：只写入 72 字节 CNG ECC P-256 公钥 blob（`keyId` 为它的 SHA-256 小写十六进制）；若某个 KSP 在 `ExportPolicy=None` 下不让导出公钥 blob，则由公开参数拼出等价 72 字节 blob，绝不导出私钥、绝不降级为可导出私钥或静态口令。信任公钥用 `icacls` 把“父目录 + 文件”收紧为只允许 **Administrators + SYSTEM** 完全控制（失败即中止，fail-closed）；人工与自动的密钥名、信任公钥文件名与暂存路径彼此隔离，跨模式使用会被拒绝。
2. **信封长相**：`BCDSIG-v1.<payloadBase64Url>.<signatureBase64Url>`，无填充 Base64Url，总长 ≤ 2048 字符；payload 是固定字段顺序的规范 JSON（`schemaVersion=1`、`action="BCD-OVERWRITE"`、`planSha256`、`jobId`、`diskNumber`、`windowsPartitionNumber`、`espPartitionNumber`、`bootMode`、`nonce`（16 字节随机值的 Base64Url）、`issuedAtUtc`、`expiresAtUtc`、`keyId`），字段顺序/大小写/时间格式被改过也判非法。签名用 ECDSA P-256 + SHA-256、P1363 固定 64 字节格式（`r || s`）。
3. **有效期**：`expiresAtUtc > issuedAtUtc`，且总时长不超过所用信任锚的上限——人工锚 `security` 目录下 `bcd-trust-v1.pub` 为 **10 分钟**，无人值守锚 `bcd-trust-auto-v1.pub` 为 **45 分钟**（信封必须活过「一次性重启 + PE 载入 ramdisk」这段无人可干预的时间）；结构校验硬上限取 45 分钟，签发端按密钥模式再收紧。`issuedAtUtc` 最多允许比当前时间晚 **2 分钟**（容忍时钟偏差）。过期、超出锚上限或时间异常一律拒绝。
4. **计划怎么带信封**：
   - v2 计划（`desktopops.deployment-plan`）的新字段是 `bcdApproval: { token: "BCDSIG-v1..." }`，只允许 `auto` 模式固化；旧字段 `bcdToken` 在 v2 里出现会报迁移错误。`DeploymentPlanHasher.Compute` 会排除 `planSha256`、`authorization`、`bcdApproval`、`progress`，所以“先签名、后写 Authorization/计划哈希”不会自引用，且旧计划（无 `bcdApproval`）的哈希完全不变；
   - v1 计划（`pe-guided prepare` 非 `--v2`）的 `bcdToken` 字段现在只放 `BCDSIG-v1...` 信封（同样仅 `auto` 可固化）；
   - `manual`/`probe` 计划不得固化信封；`probe` 只演练，不需要信封。
5. **App 闭环**：自动模式（默认）在准备/注册前调用 `CngBcdApprovalService` 的 `Unattended` 模式静默签发：v1 计划在 `PrepareAsync` 直接写入 `bcdToken` 并暂存 `bcd-trust-auto-v1.pub`；v2 计划在 `RegisterBootAsync` 前的 `TryAuthorizeStagedPlanAsync` 写入 `bcdApproval`（并补齐 `Authorization`）与自动信任锚；失败则**不注册引导、不写部分授权**。若选 `manual`，App 只确保人工信任公钥 `bcd-trust-v1.pub` 已暂存（可能弹 CNG 保护窗口）并写人工授权，不往计划里塞信封。执行中心在写入 BCD 前仍需二次确认，写入后由你点击“立即重启开始安装”，不会自动重启。
6. **CLI**：
   - `deploy bcd-authorize --plan <计划文件> [--out <envelope.txt>]`：`auto` 计划在交互与非交互会话都直接静默签发（`DesktopOps-BcdApproval-Auto-v1`），把 `bcdApproval`（v2，同时补齐 `Authorization(ExpertFinal)`）或 `bcdToken`（v1）写回计划并暂存自动信任锚；`manual` 计划要求可见交互桌面，经 CNG 高保护弹窗签发，不改计划文件，只打印/写出信封让你粘贴给 PE。`--out` 写纯信封文本（UTF-8 无 BOM）。
   - `pe-guided prepare --mode auto`：未给 `--bcd-token` 时直接静默用自动机器密钥签发并暂存 `security\bcd-trust-auto-v1.pub`，交互/非交互会话都不弹 CNG 窗口、不需要密码；若显式提供 `--bcd-token <BCDSIG-v1...>`，会先做结构 + 计划绑定 + **自动信任公钥**验签，验签失败退出码 2，不会降级；
   - `deploy --stage deploy` / `pe-guided` 的 `--bcd-token` 同样只收信封；`--stage deploy` 另需配套 `--bcd-public-key`（暂存信任公钥路径）、`--bcd-plan-sha256` 与 `--bcd-job-id`（信封绑定的计划哈希与作业号，必须成对提供）。
7. **PE 侧怎么验**：
   - `PeGuidedOrchestrator.RunAsync` 在加载计划、校验通过后、进入任何盘符/阶段前完成验签（此时 D08 还没格式化，暂存里的信任公钥可读）：从“当前计划所在目录的固定相对路径”读取对应信任公钥——`auto` 计划只认 `security\bcd-trust-auto-v1.pub`，`manual` 计划只认 `security\bcd-trust-v1.pub`；该文件及其整条目录链不得是重解析点/符号链接，大小必须正好 72 字节且为合法 ECDSA P-256 公钥；**绝不信任信封自报公钥**；
   - `auto`：读取计划里固化的信封，校验 `keyId`、签名、时间、计划上下文（`planSha256`/`jobId`/磁盘/分区/`bootMode`）全部一致；
   - `manual`：提示不再显示固定答案，只显示主确认串 `DEPLOY-R-...` 与“请粘贴 BCDSIG-v1 信封”，人工输入主确认串 + 信封，最多 3 次，每次都用完整验签；信封由主机端 `deploy bcd-authorize` 现签（10 分钟内有效）；
   - 纵深防御：`DeployStageExecutor` 的 G03/D06 也会独立再验一次（不依赖 orchestrator 的结论）；验签结论在 G03 缓存后供后续步骤使用。
8. **一次性消费账本（跨 PE 重启）**：`DeployStageExecutor` 在 D09c 之后、D09e 清除旧 ESP BCD / D10 `bcdboot` 之前插入 **D09d.bcd-approval-consume**：
   - UEFI 写 ESP 持久目录 `S:\EFI\DesktopOps\bcd-approval-consumed.json`（ESP 在 D09e 只删 `EFI\Microsoft\Boot\BCD` 及日志，不会删这个目录）；Legacy 写目标系统卷 `W:\DesktopOps\bcd-approval-consumed.json`；
   - 记录 `{nonce, planSha256, jobId, consumedAtUtc}`，用临时文件 + 原子替换落盘；这是 D08 格式化之后、任何 BCD 修改之前的位置；
   - 同一 `(nonce, planSha256, jobId)` 的中断重试幂等允许（`AlreadyConsumedBySameJob=true`），同一作业用新信封可覆盖账本；**不同 job 或不同计划**重用 → 拒绝并提示“拒绝跨作业/跨计划重放”；账本损坏/不完整或写失败 → 立即阻断，D09e/D10 不会执行；
   - 阶段成功后 `ClearEspBootSequenceAsync` 对同一作业的收尾 BCD 修改沿用已消费记录，不二次索要授权。

#### 2.2.2 出错了会怎样（全部 fail-closed）

- `manual` 模式 CNG 弹窗被取消、无交互桌面、KSP 拒绝、`ForceHighProtection` 失败，或自动模式建钥/签名/暂存失败 → `BcdApprovalException`，App/CLI 返回错误（CLI 退出码 **2**），不产生信封、不写部分授权、不注册引导；
- 输入旧口令 `BCD-OVERWRITE-OK` → 迁移错误（见上），不会当成有效授权；
- 信封格式/规范 JSON/Base64Url/长度非法、`schemaVersion`/`action` 不对、签名不是 64 字节 P1363 → 拒绝；
- `keyId` 与信任公钥不一致、签名对不上（内容被改或非本机密钥签发）→ 拒绝；
- 已过期、签发时间比当前晚超过 2 分钟、有效期超过该信任锚上限（人工 10 分钟 / 无人值守 45 分钟）、时间不是 UTC → 拒绝；
- 计划哈希/`jobId`/磁盘/分区/`bootMode` 与当前计划对不上 → 拒绝（原文可能包含“计划哈希不一致”“目标磁盘/分区与当前计划不一致”等）；
- 信任公钥缺失、不是 72 字节 P-256 blob、是重解析点/符号链接或目录链含重解析点 → 拒绝（“未找到 BCD 授权信任公钥…”/“信任公钥无效…”/“重解析点…”）；
- 消费账本损坏、写不进去、或已被其他作业/计划消费 → D09d 阻断，尚未执行 D09e/D10，不碰 BCD；
- `pe-guided` / `deploy --stage deploy` 以上任一失败均 `Guard`（退出码 2），不执行部署链任何变更。

#### 2.2.3 怎么自己检查

- 看信任公钥：自动模式看 `C:\ProgramData\DesktopOps\security\bcd-trust-auto-v1.pub` 与暂存目录 `security\bcd-trust-auto-v1.pub`，人工模式看 `bcd-trust-v1.pub`；均应为 72 字节，`icacls` 只保留 Administrators 与 SYSTEM；
- 看签发输出：`deploy bcd-authorize` 会打印计划哈希、作业标识、公钥 `keyId`、有效期至、信任公钥路径，最后一行是信封；`--out` 文件是纯信封文本；
- 看计划：`deploy-plan.json` 里 v2 是 `bcdApproval.token`，v1 是 `bcdToken`；`manual` 计划不应出现任何信封；
- 看 PE 结果：`deploy-result.json` 的 G03/D06 步骤消息会写“主确认串与 BCD 签名授权信封均校验通过（keyId=...，有效期至 ...）”，`D09d.bcd-approval-consume` 会写账本路径与“已写入一次性消费账本”/“同一作业重试：沿用已消费…”；
- 看日志/报告：正常流程不含任何私钥或明文凭据；信任公钥与信封均不是秘密，但**未消费的信封等于一次性入场券（bearer capability）**，不要贴到公开 Issue 里。

#### 2.2.4 威胁模型边界（能防什么、防不住什么）

**能防住**：

- 没有本机 CNG 私钥的脚本/自动化无法凭公开常量伪造信封；
- 人工模式每次新造信封都必须通过 `ForceHighProtection` 的 Windows 安全中心 CNG 保护窗口（首次设置/确认密钥保护密码，之后输入该密码并点“允许”；取消/不允许即失败，无静默降级分支）；自动模式使用独立的不可导出自动机器密钥静默签发，不要求现场人工确认，但同样绑定计划/目标/作业/45 分钟有效期与一次性消费账本，并受本机管理员/ACL 边界保护；
- 改计划、换盘/分区、换作业、过期、未来签发、旧常量提交、篡改信封负载/签名、替换成非可信公钥（`keyId` 不符）全部拒绝；
- 同一个信封在消费账本记录后被另一作业/计划重放会被拒绝。

**防不住（应用外闸限，应用层不夸大）**：

- 已经取得**管理员或 SYSTEM 权限**、能控制当前进程、暂存目录或引导后续命令的攻击者，可以绕过 DesktopOps 直接调用 `bcdedit`/`bcdboot`，或替换信任公钥文件，或窃取尚未消费的预授权信封（bearer capability）；这不是应用层确认串能解决的，需要 Secure Boot、BitLocker 预启动 PIN、WDAC/AppLocker 等 OS 策略兜底；
- 预授权 `auto` 信封在 45 分钟有效期内、消费之前，谁拿到信封原文谁就能在匹配的同一计划/作业上使用；ACL、短 TTL、一次性消费账本只是把窗口压小；
- 人工模式的 CNG 保护窗口仅证明“当前交互会话里有人知道密钥保护密码并点了允许”；它不是 Windows 登录身份认证，不提供抗抵赖或远程审计意义上的“人机在场证明”，密钥保护密码仍可能被当前用户泄露或被拥有管理员权限的攻击者重置/重建密钥；自动模式不声称“人在现场”，其 `UIPolicy=null` 密钥攻击者可被同样管理员权限直接调用，因此安全强度依赖 ACL、短 TTL 与一次性消费账本；
- 信任公钥由本机生成（每台机器一把，不依赖发布者私钥分发到终端），并由 ACL 保护；它不作为信封自报字段被信任，所以“信封里自带公钥”的方案不会通过。

#### 2.2.5 旧静态口令迁移

- 所有入口（`pe-guided` manual/auto、`deploy --stage deploy`、`deploy bcd-authorize`、计划校验、manifest 加载）遇到 `BCD-OVERWRITE-OK` 都拒绝并给出迁移提示，没有 release 兼容旁路；
- 旧 auto 计划（计划里固化旧口令）需要重新生成计划：跑 `deploy bcd-authorize --plan <计划>`（v1 会写回 `bcdToken`，v2 会写回 `bcdApproval` 并补齐 `Authorization`），或 `pe-guided prepare --mode auto` 交互重签；
- manifest 的 `confirm.bcdOverwriteToken` 字段已废弃：加载 `p4c/deploy.yaml` 时若出现该字段会直接报错，必须改为 `confirm.bcdApprovalMode: signedEnvelopeV1`（且只能是这个值）；
- 旧手册里的 `--bcd-token BCD-OVERWRITE-OK` 示例全部作废，改为 `--bcd-token BCDSIG-v1...`（信封由 `deploy bcd-authorize` 输出）。

### 2.3 给几次机会

`pe-guided` 的 `manual` 模式下，人工输入“主确认串 + BCD 签名授权信封”最多允许 **3 次**；连续对不上就 fail-closed 退出（摘要含“确认串校验失败（含 BCD 签名授权信封；3 次不通过或输入结束）”）。`auto` 模式把主确认串和 BCD 签名授权信封固化进计划，但主确认串必须与四要素完全匹配、信封必须通过完整验签，并且 PE 侧命令行还要带 `--auto` 才算数；`probe` 模式不需要确认串，因为它根本不写盘。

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
| R05 | BCD 覆盖风险必须提供 CNG 签名的 `BCDSIG-v1` 授权信封（绑定计划哈希，旧静态口令已废弃） | 阻断（执行态） |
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

### 5.3 日志脱敏（统一在出口处）

所有日志、证据与脚本日志都遵循**先脱敏、后落盘/输出**：

- 文本级：`DesktopOps.Core` 的 `LogRedactor.RedactText` 会替换 XML 密码节点、JSON 凭据字段、`password=...`/`token: ...` 键值、裸命令行凭据参数（`--password xxx` 等）以及 URL userinfo（`https://user:pass@host` → `<redacted:sha256:...>@`）；`RedactAndTruncate` 保证先完整脱敏再截断，不会把凭据切半漏检；
- 结构化：`StructuredLogger` 在把 `LogEntry` 交给所有接收器（JSONL 文件、界面日志流、测试/内存接收器）之前统一 `Redactor.Redact`，属性里的嵌套字典/`JsonElement` 也会递归脱敏；`JsonLineFileLogSink` 自身也会兜底脱敏；
- 证据：`EvidenceRemoteExecutor` 与集成测试的 `RecordingRemoteExecutor` 对 `Message`/`StandardOutput`/`StandardError`/`Json` 统一走同一“先脱敏后截断”逻辑，并用 `SemaphoreSlim` 串行化 `calls\*.json` 与 `commands.jsonl` 写入，`ScriptSha256` 保持原样；
- PE 钩子日志：`PeGuidedOrchestrator.AppendHookLog` 写前对整行 `LogRedactor.RedactText` 并清理换行；
- 生成的首登 PowerShell 脚本：`DebloatScriptBuilder`（`Protect-Log`）、`OptimizeScriptBuilder`（`Opt-Log`）、`OemScriptBuilder`（`Oem-Log`）、`ImmunityScriptBuilder`（`Imm-Log`）在写日志前做同样的 URL userinfo / 键值 / 裸参数脱敏，并显式用 UTF-8 无 BOM 追加；日志写失败不再静默：向标准错误输出 `log-write-failed: ...`，结果写失败会进入结果对象 `errors`（`result-write-failed: ...`），优化 `summary.json` 写失败记 `summary-write-failed` 警告；
- 源码治理：单元测试 `LogWriteSourceGovernanceTests` 扫描 `src/**/*.cs` 的 `File.AppendAllText*` / 日志 `WriteAllText*`，只允许白名单（`JsonLineFileLogSink`、已脱敏的 `EvidenceRemoteExecutor`、已脱敏的 hook log 等）；App 组合根测试断言生产日志器为 `StructuredLogger`；
- 动态下载入口：`download.type: api` 的解析日志 `software.download.apiResolved` 只记录 `packageId`、入口 host 与解析出的 host，**不记录带 `auth_key` / `sign` 的完整签名 URL 与查询串**；URL 与请求头里的签名模板（`{timestamp}` / `{timestamp_ms}` / `{nonce}` / `{md5(...)}`）只在内存中展开，不落盘。

日志文件位置：`C:\ProgramData\DesktopOps\logs\desktopops-yyyyMMdd.jsonl`；界面「日志」页实时同步，最多保留 2000 条。报告与证据：`--evidence <dir>` 下的 `report.json`/`report.html`，以及 `docs\testing\artifacts\<时间戳>\` 里的逐次调用记录，均先脱敏再写入/截断。远程调用记录包含：目标主机、脚本名、脚本哈希、开始/结束时间、退出码、耗时、重试次数；失败信息也脱敏。

## 6. 联网行为

| 场景 | 会不会联网 | 说明 |
|---|---|---|
| 镜像获取（HTTP/HTTPS） | 会 | 用户主动填地址；匿名下载，URL 里不允许带用户名密码 |
| 镜像获取（ED2K/BT） | 会 | 走用户粘贴的链接与 `manifests/ed2k/servers.yaml` 里的服务器；Aria2 Next 仅监听本机回环随机端口，RPC 密钥写入临时配置且不进入日志；ED2K 默认通过 UPnP 在路由器上映射随机端口以争取 High ID，退出时关闭 |
| 软件安装下载、源探测与状态检测 | 会 | 按 `manifests/software/catalog.yaml` 的官方/开源来源或 GitHub 镜像下载，执行下载完整性校验（`download.sha256`、GitHub Release API digest；二者都有须一致，HTML 回退与 Scoop 引导脚本必须有固定 sha256；`scoop` 脚本 URL 固定 commit），并对 Scoop 本体源、main bucket、pip 索引镜像组做健康/测速探测（CN 优先、全部镜像失败回退官方源；空响应与非索引 HTML 错误页判为不健康）；`download.type: api` 仅允许不含 userinfo 的 HTTPS 官方入口（URL 与请求头值支持 `{timestamp}` / `{timestamp_ms}` / `{nonce}` / `{md5(...)}` 模板展开，禁止 `Host` / `Content-Length` 头，请求头最多 10 项），入口请求 20 秒超时、响应体上限 4MB、不主动附带 Cookie，解析结果仅接受 HTTPS 直链，短时效签名首轮失败自动重解析一次，解析日志只记录 host 不记录完整签名 URL/query；进程日志对 URL 凭据与 token/password 等键值脱敏；装后写 pip 源时若环境变量 `PIP_INDEX_URL` 非空，pip 优先用该环境变量并给出提示（与 pip 官方优先级一致：命令行 > 环境变量 > 配置文件）；`Profile.ps1` 原子替换并保留 `.desktopops.bak` 备份，畸形受管标记拒绝改写。状态检测查询 GitHub Release / winget 最新版本（只读查询，20 分钟内存缓存仅作用于这两类版本查询；下载与源选路缓存由 `routePolicy.cacheMinutes` 控制） |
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
- `pe boot register`：`pe boot unregister --allow-mutations` 取消一次性引导并清暂存（暂存里的 `security\bcd-trust-auto-v1.pub`/`security\bcd-trust-v1.pub` 随之清掉；`C:\ProgramData\DesktopOps\security\` 下的本机信任锚不会随暂存删除，可在确认不再使用对应模式的密钥后人工清理）；
- BCD 授权信封：有效期不超过所用信任锚上限（人工 10 分钟 / 无人值守 45 分钟）且消费后不可跨作业/跨计划重放；过期或需要重试时重新运行 `deploy bcd-authorize --plan <计划文件>` 签发，不要手工复制/改写计划或账本。
- `pe build`：源 ISO 只读，不需要回滚；不想要了删输出目录即可。
- `unattend` 导出：删对应时间戳目录。
- 镜像缓存：`image cache clean --iso-sha256 <哈希>` 或 `--all --yes`。
- 不能自动回滚的部分（分区、格式化、Apply-Image、BCD 重写）：执行前请先做快照或备份，详见 [failure-recovery.md](failure-recovery.md)。

更完整的失败排查见 [failure-recovery.md](failure-recovery.md)。
