# 命令行参考（CLI Reference）

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下表简写为“管理员（非终末地）”。

命令行程序是 `DesktopOps.Cli.exe`。编译后在：

```powershell
src\DesktopOps.Cli\bin\Debug\net10.0-windows10.0.22621.0\DesktopOps.Cli.exe
```

建议先 `cd` 到仓库根目录再运行（很多命令会向上查找 `manifests/`）。需要管理员（Windows 系统权限，非终末地）的命令会单独标明。

## 0. 通用约定

| 约定 | 说明 |
|---|---|
| 闸门二选一 | 所有会改东西的命令都必须显式写 `--dry-run` 或 `--allow-mutations`，少写、同时写都会被拒绝 |
| 目标主机 | 远程类命令必须用 `--target <host>`，或先设环境变量 `DESKTOPOPS_VM_HOST`；**没有任何默认目标**，且会拒绝 `localhost`、本机名、本机 IP |
| 端口与凭据 | `--port <n>` 默认 5985（WinRM）；`--credential <name>` 默认 `vm`，对应 `C:\ProgramData\DesktopOps\credentials\<name>.bin` |
| 登记凭据 | 先运行 `powershell -ExecutionPolicy Bypass -File scripts\vm-credential.ps1 -Name vm`，按提示输入用户名密码（DPAPI CurrentUser 加密） |
| 退出码 | `0` 成功；`1` 执行失败（`InvalidOperationException`、I/O 失败）；`2` 参数或环境错误（未知命令、参数缺失、ArgumentException）。个别子命令有专用码（如部署非管理员（非终末地）阻断为 2、`pe-guided` 非 PE 为 NotPe） |
| 帮助 | `DesktopOps.Cli help`、`--help`、`-h` |

---

## 1. `remote` —— 远程编排（WinRM）

> 定位提醒：这是**测试与编排用途**的远程能力，不是“本地重装”的主路径。目标必须是另一台机器，工具拒绝把命令落到开发机自己身上。

```text
DesktopOps.Cli remote <ping|collect|snapshot|appx|run-plan|cleanup|debloat|configure|rollback> [选项]
```

| 子命令 | 做什么 | 关键参数 |
|---|---|---|
| `ping` | 测试能否连上目标机 WinRM | `--target <host> [--port 5985] [--credential vm]` |
| `collect` | 只读采集目标机信息 | 同上 |
| `snapshot --out <file>` | 把目标机当前状态快照存成文件（供前后比对） | `--target <host> --out <file>` |
| `appx --out <file>` | 只读清点已安装与预置的 AppX | `--target <host> --out <file>` |
| `run-plan --plan <file>` | 按 JSON 计划逐步执行；有 journal 可断点续跑 | `[--journal <file>] [--dry-run]` |
| `cleanup --run-id <id>` | 清理某次运行留下的临时资产 | `--target <host> --run-id <id>` |
| `debloat` | 去臃肿三阶段：`debloat-appx-NN`（卸 AppX）→ `debloat-optimize`（注册表/任务）→ `debloat-defender`（策略/服务） | `--dry-run \| --allow-mutations`、`[--only appx\|optimize\|defender]`（支持前缀）、`[--out <dir>]`（默认 `artifacts/debloat-<时间>`）、`[--manifest-root <dir>]`（默认向上找 `manifests/debloat`） |
| `configure` | 在线后配置（P4-B），按 profile 跑步骤 | `--profile baseline|full`（默认 baseline）、`--dry-run \| --allow-mutations`、`[--approve <id>]*`（可多次、支持前缀如 `B80-`）、`[--only <ids>]`、`[--skip <ids>]`、`[--evidence <dir>]`、`[--journal-dir <dir>]`、`[--force]`、`[--manifest-root <dir>]` |
| `rollback` | 按 B01 备份还原（固定 rollback profile，9 步 RB-*） | `--dry-run \| --allow-mutations` |

**红线步骤（真实执行必须 `--approve`，否则整步 Skipped 且零远程调用）**：`B11`（secedit 实写）、`B71`、`B72`、`B80`、`B85`、`B86`、`B89`。写完整 ID 或前缀都行，例如 `--approve B11` 或 `--approve B11-secedit-apply`。

**断点续跑**：同一 `profile + target` 的已成功步骤下次自动跳过；`--force` 清掉旧 journal 从头来。dry-run 用单独的 `-dryrun` 通道，不会让实跑误跳过。

**证据目录**（`--evidence <dir>`，默认 `state` 同级 `artifacts/p4b-<时间>`）：`report.json`（camelCase）、`report.html`（中文）、`calls\<NNN>-<step>.json`、`journal\<planId>.json`。

**示例**：

```powershell
# 演练（零写入）
DesktopOps.Cli remote configure --target 172.16.20.10 --profile baseline --dry-run `
  --journal-dir D:\work\journal --evidence D:\work\evidence

# 真实执行，逐条批准红线
DesktopOps.Cli remote configure --target 172.16.20.10 --profile baseline --allow-mutations `
  --approve B11-secedit-apply --evidence D:\work\evidence

# 回滚
DesktopOps.Cli remote rollback --target 172.16.20.10 --allow-mutations
```

> `debloat --allow-mutations` 会通过策略停用 Microsoft Defender（不删文件、不删服务注册），重启后生效；开启篡改保护时策略可能被拒绝，引擎会读回并如实报告。

---

## 2. `image` —— 镜像检查与缓存

```text
DesktopOps.Cli image <inspect|cache list|cache clean> [选项]
```

| 子命令 | 做什么 | 参数 |
|---|---|---|
| `inspect` | 计算 ISO 的 SHA256，并只读挂载探测（读映像索引），结束后自动卸载并复查无残留 | `--iso <file> [--cache-root <dir>]` |
| `cache list` | 列出镜像缓存条目 | `[--cache-root <dir>]` |
| `cache clean` | 清理缓存 | `--iso-sha256 <64位十六进制>` 或 `--all --yes`；`[--cache-root <dir>]` |

- 缓存根目录默认取 `settings.json` 的 `wimCache.root`，其次取发布目录下的 `wimcache`（部署用的 wimcache）；应用界面的镜像缓存则在 `C:\ProgramData\DesktopOps\cache\images`。
- ISO 只读挂载，无论成功失败都在 `finally` 中卸载并复查。

---

## 3. `deploy` —— 部署计划与宿主机/WinRE 阶段

```text
DesktopOps.Cli deploy --plan --target <host> --iso <file> [选项]
DesktopOps.Cli deploy bcd-authorize --plan <deploy-plan.json> [--out <envelope.txt>]
DesktopOps.Cli deploy --stage host   [--dry-run|--allow-mutations] --vmx <file> --iso <file> [选项]
DesktopOps.Cli deploy --stage deploy [--dry-run|--allow-mutations] --disk <n> ... [选项]
```

### 3.1 `--plan`（闸门 2：只读规划，仅 dry-run）

| 参数 | 说明 |
|---|---|
| `--plan` | 必填；只生成计划与证据 JSON，零写盘 |
| `--target <host>` | 必填（或 `DESKTOPOPS_VM_HOST`） |
| `--iso <file>` | 必填；只读挂载，`finally` 卸载 |
| `--mode R` | 闸门 2 目前只放行方案 R |
| `--esp <disk>:<part>` | 多个合法 ESP 时必须显式指定 |
| `--index <n>` | 指定 install 索引（必须存在） |
| `--port` / `--credential` | 默认 5985 / `vm` |
| `--manifest-root` / `--templates-root` / `--cache-root` / `--out` | 覆盖默认路径 |

输出会写清：目标盘/分区、ESP 决策、features、主确认串样例、`BCD 覆盖授权：signedEnvelopeV1（需要 CNG 签名的 BCDSIG-v1 授权信封，绑定本计划哈希与目标；旧静态口令已废弃）`、模板预览、证据文件路径、阻断原因（若有）。

### 3.2 `--stage host`（闸门 3：宿主机段）

作用：快照 → 校验 → 关闭虚拟机 → 挂 ISO → 设引导顺序 → 启动。参数：`--vmx <file>`、`--iso <file>`、`[--snapshot-name <name>]`、`[--vmrun <path>]`（默认 `C:\Program Files\VMware\VMware Workstation\vmrun.exe`）、`[--out <json>]`。

### 3.3 `--stage deploy`（闸门 3：WinRE 段）

执行链：环境/提权/确认串守门（G03/D06 含 BCD 签名授权信封验签）→ 盘符 → 复测 → 格式化 → Apply-Image → 离线驱动/补丁 → **D09d 一次性消费账本** → 清除旧 ESP BCD → bcdboot → NetFx3 → unattend。参数很多，常用的有：

| 参数 | 说明 |
|---|---|
| `--confirm-token <DEPLOY-R-...>` | 四要素主确认串，例如 `DEPLOY-R-0-3-WINDOWS-63` |
| `--bcd-token <BCDSIG-v1...>` | BCD 覆盖签名授权信封（**只接受 `BCDSIG-v1.<payload>.<signature>`**；旧静态口令 `BCD-OVERWRITE-OK` 会报迁移错误；需先用 `deploy bcd-authorize` 签发；有效期上限按信任锚：人工 10 分钟、auto 无人值守 45 分钟） |
| `--bcd-public-key <file>` | 验签用信任公钥路径（通常为暂存目录的 `security\bcd-trust-v1.pub`）；缺省无法验签会阻断 |
| `--bcd-plan-sha256 <64hex>` / `--bcd-job-id <text>` | 信封绑定的计划哈希与作业标识，**必须成对提供**；少一个或对不上验签失败 |
| `--disk` / `--windows-partition` / `--esp-partition` / `--windows-size-gb` / `--index` | 目标磁盘与索引；缺省取 `manifests/p4c/deploy.yaml` 的 `stage` 段 |
| `--share-unc` / `--share-letter` / `--windows-letter` / `--esp-letter` / `--windows-label` / `--discriminator` | 介质共享、盘符与卷标；`--discriminator` 用于构造主确认串的卷标/SN 判别串 |
| `--media-root` | 覆盖 WinPE 下的 ISO 挂载根（默认自动探测） |
| `--boot-mode auto\|uefi\|legacy` | 默认 `auto`（PE 内按 `PEFirmwareType` 探测）；`legacy` = MBR + 活动分区 + `bcdboot /f BIOS`，无需 ESP |
| `--driver-dirs <a;b>` | 离线驱动目录（`;` 分隔，解压到含 `.inf` 的目录层，DISM `/Add-Driver /Recurse`） |
| `--driver-packages <a;b>` | 离线补丁包（`.msu`/`.cab`，如 NVMe 补丁） |
| `--first-boot-evidence` / `--first-boot-evidence-share <unc>` | 注册首登 SYSTEM 任务回收证据与清理报告（执行后自删）；可选额外复制到共享 |
| `--force` | 强制推进（谨慎使用） |

> 注意：部署规则 C02 要求“目标盘 GPT 且 UEFI 启动”；`--boot-mode legacy` 是 PE 内探测参数，与规则库的默认放行条件不完全一致，使用前请看 [support-matrix.md](support-matrix.md)。

### 3.4 `deploy bcd-authorize`（CNG 签发一次性 BCD 授权信封）

**这是什么 / 为什么要这样**：方案 R 覆盖 BCD 前需要一把“会过期的签名钥匙”。`deploy bcd-authorize` 按计划模式选择保护方式：`auto` 计划用独立的自动模式机器密钥（`DesktopOps-BcdApproval-Auto-v1`，不可导出、无 UI 弹窗）直接签发并写入 `security\bcd-trust-auto-v1.pub`，可在 WinRM/服务等非交互会话运行；`manual` 计划在交互桌面用 `DesktopOps-BcdApproval-v1`（`ForceHighProtection` 弹窗）签发并写入 `security\bcd-trust-v1.pub`。两种模式密钥与信任锚隔离。

**窗口怎么点（仅 manual）**：`auto` 计划全程静默签发，不弹任何窗口，也不要求密码/交互桌面；`manual` 计划在交互桌面会弹 Windows 安全中心 CNG 保护窗口——首次建钥是“此应用需要创建加密密钥”，需设置并确认“创建密码/确认密码”（这是 CNG 密钥保护口令，DesktopOps 不保存；请自行记住）后点“确定”；之后每次签发是“需要凭据”，输入该密码后点“允许”。点“取消/不允许”即失败退出码 2，不会输出信封。

```powershell
# 手动模式：不改计划文件，打印信封（同时落一份纯文本到 envelope.txt）
DesktopOps.Cli deploy bcd-authorize --plan C:\DesktopOpsPE\deploy-plan.json --out C:\Users\me\envelope.txt

# 自动模式（auto）：签发后自动把 bcdApproval（v2）或 bcdToken（v1）写回计划，并补齐 v2 的一次性人工授权
DesktopOps.Cli deploy bcd-authorize --plan C:\DesktopOpsPE\deploy-plan.json
```

| 项 | 说明 |
|---|---|
| `--plan <deploy-plan.json>` | 必填；支持 v1 与 v2 计划；`probe` 计划不需要授权，直接退出码 2 |
| `--out <file>` | 可选；把信封原文按 UTF-8 无 BOM 写入文件（`manual` 模式粘贴给 PE 用） |
| 输出 | 计划哈希、作业标识、公钥 `keyId`、有效期至、信任公钥路径、信封全文；auto 静默签发失败或 manual CNG 弹窗取消/失败都不输出信封 |
| 对计划的影响 | `auto` 计划写回签名信封（v2 还会在缺失时补 `Authorization(ExpertFinal)`）并重新 Final 校验；`manual` 计划文件不改（手动模式计划不得固化信封） |
| 退出码 | `0` 成功；`2` 缺少 `--plan`/文件不存在/读取或校验失败/`probe` 计划/CNG 取消或失败/签发自检失败/写回后校验失败 |
| 前提 | `auto` 计划可在交互或 WinRM/服务/重定向等非交互会话静默签发；`manual` 计划必须在有交互桌面的会话（非 Session 0、未重定向标准输入输出）中运行，无交互会话会在签名前直接报错并退出码 2，不会挂起等待也不会降级 |
| 密钥保护密码 | 仅 `manual` 模式：首次建钥由 Windows 安全中心要求设置并确认，之后每次签名要求输入该密码并点“允许”；DesktopOps 不保存/不记录密码，忘记后需人工删除本机人工 CNG 密钥与信任公钥后重建。`auto` 模式使用不可导出的自动机器密钥，无密码输入 |

**出错了会怎样**：manual CNG 弹窗取消、manual 无交互桌面、auto 建钥/签名/暂存失败、无有效计划或计划校验失败、`probe` 计划都会退出码 2，且不会产生有效信封、不会写部分授权；旧口令 `BCD-OVERWRITE-OK` 会被当作非法值拒绝并提示迁移。

**怎么自己检查**：看 `C:\ProgramData\DesktopOps\security\bcd-trust-v1.pub` 与计划目录 `security\bcd-trust-v1.pub` 是否存在（72 字节，ACL 仅 Administrators + SYSTEM）；`auto` 计划 JSON 里是否有 `bcdApproval.token`（v2，`BCDSIG-v1...`）或 `bcdToken`（v1）；信封有效期上限按信任锚（人工 `bcd-trust-v1.pub` 10 分钟、auto `bcd-trust-auto-v1.pub` 45 分钟），过期或超出锚上限都要重新签发。介质卷上的计划书容灾副本 `<介质卷>\DesktopOpsPE\deploy-plan.json` 必须与系统盘暂存目录同版本（签名之后会再刷一次），两份不一致时 PE 取最后写入最新的一份。

---

## 4. `pe` —— 定制 PE 与引导注册

```text
DesktopOps.Cli pe build  --source <PE.iso> --output <dir> [--payload <dir>] [--manifest-root <dir>] [--allow-mutations]
DesktopOps.Cli pe boot register   --wim <WIM> [--sdi <BOOT.SDI>] [--staging <dir>] [--description <text>] [--allow-mutations] [--force]
DesktopOps.Cli pe boot status
DesktopOps.Cli pe boot unregister [--allow-mutations]
```

| 子命令 | 做什么 | 输入 / 输出 / 注意 |
|---|---|---|
| `pe build` | 从 FirPE ISO 提取 WIM 副本并注入钩子与载荷 | 默认 dry-run，只把构建计划写到 `%ProgramData%\DesktopOps\pe-builds\<planId>\plan.json`；加 `--allow-mutations` 才真正提取与注入，产物含 `report.json`（输出 WIM 路径与 SHA256）。**源 ISO 只读不改**；钩子来自 `manifests/pe/assets/onBootFinished.cmd`；FirPE 结构由 `manifests/pe/firpe.yaml` 约束 |
| `pe boot register` | 把 WIM/SDI 暂存到系统盘并写一次性引导序列 | 暂存目录默认 `C:\DesktopOpsPE`，**必须在系统盘**；默认 dry-run 只落计划；`--allow-mutations` 才写 BCD 并逐项 verify；`--force` 覆盖已有注册。注册后请优雅关机再开机，勿硬重置。工具不会自动重启 |
| `pe boot status` | 查看 PE 引导状态 | 显示暂存目录与文件、加载器条目 GUID、待执行 bootsequence、`{ramdiskoptions}`、钩子结果 |
| `pe boot unregister` | 取消一次性引导并清理暂存 | 默认 dry-run；`--allow-mutations` 才真正清理 |

---

## 5. `pe-guided` —— PE 内引导部署（及主机端准备）

```text
# PE 内运行（钩子入口）
DesktopOps.Cli.exe pe-guided [--plan <file>] [--staging <dir>] [--templates-root <dir>] [--media-root <dir>]
                              [--auto] [--force] [--first-boot-evidence] [--first-boot-evidence-share <unc>]

# 主机端（Windows 里）写计划
DesktopOps.Cli pe-guided prepare --staging <dir> --disk <n> --windows-partition <n> [--esp-partition <n>]
        --capacity-gb <n> --index <n> [--discriminator <text>] [--mode manual|auto|probe]
        [--media-root <dir>] [--share-unc <unc> --share-letter <x:>] [--windows-letter W:] [--esp-letter S:]
        [--windows-label WINDOWS] [--driver-dirs a;b] [--driver-packages a;b] [--description <text>]
        [--templates-root <dir>]
        [--confirm-token <DEPLOY-R-...> --bcd-token <BCDSIG-v1...> --reboot-on-success]   # 仅 --mode auto
        [--v2]

# 手动模式：先签发一张 ≤10 分钟有效的 BCD 授权信封，再在 PE 里粘贴
DesktopOps.Cli deploy bcd-authorize --plan <staging>\deploy-plan.json --out <envelope.txt>
```

| 项 | 说明 |
|---|---|
| PE 侧流程 | 定位 `deploy-plan.json` → 环境/提权守门 → 计划校验与 BCD 授权验签（D08 之前）→ 确认串（`auto` 模式还要命令行带 `--auto`）→ 复用 deploy 执行链（含 **G03/D06 复验** 与 **D09d 一次性消费账本**）→ 结果回写 RAM 卷/暂存/目标盘/ESP → 重启询问 |
| `manual` | PE 内人工键入主确认串 `DEPLOY-R-...`，再粘贴主机端 CNG 签发的 `BCDSIG-v1...` 信封（先用 `deploy bcd-authorize --plan <计划>` 签发，10 分钟内有效），最多 3 次；计划内不得固化确认串/信封 |
| `auto` | 主确认串与 `BCDSIG-v1` 签名授权信封由准备端固化进计划（使用独立自动机器密钥 `DesktopOps-BcdApproval-Auto-v1` 静默签发，无 CNG 弹窗/密码）；PE 侧仍需 `--auto` 双保险并只认 `security\bcd-trust-auto-v1.pub`；仅 `rebootOnSuccess=true` 时自动重启（10 秒） |
| `probe` | 只渲染 dry-run 计划并回写结果，零变更、不重启 |
| `--bcd-token` | 仅接受 `BCDSIG-v1.<payload>.<signature>` 信封；给旧口令 `BCD-OVERWRITE-OK` 会报迁移错误。prepare `--mode auto` 未给 `--bcd-token` 时直接静默用自动机器密钥签发（交互/非交互均可）；给了 `--bcd-token` 会先按自动信任公钥验签，失败退出码 2（不会降级） |
| `--v2` | 生成 v2 闭环计划（`desktopops.deployment-plan`）：自动计算 `planSha256`、写入暂存期望文件清单；`--mode auto` 时写入一次性授权 `Authorization(ExpertFinal)` 与 `bcdApproval`（绑定计划哈希，PE 侧缺授权或信封即拒绝） |
| 守门 | 非 WinPE 退出（NotPe）；非管理员（非终末地）/未提权拒绝（Guard）；结构非法、确认串不匹配、缺少 `--auto`、信封被改/过期/换盘/换作业、信任公钥缺失或路径含重解析点一律 fail-closed（退出码 2） |
| 结果文件 | `deploy-result.json`（kind=`desktopops.pe-guided-result`），回写暂存目录与 `X:\DesktopOps`；`deploy-result.json` 的步骤消息会显示 G03/D06 验签通过（keyId/有效期）与 D09d 账本消费结果 |

> 主机端 `prepare` 需要 `--templates-root` 或当前目录树里能找到 `templates/diskpart`，否则报错退出。
>
> 信任公钥：首次签发会在 `<计划目录>\security\` 放对应模式的 72 字节公钥（auto：`bcd-trust-auto-v1.pub`；manual：`bcd-trust-v1.pub`，仅 Administrators + SYSTEM 可写）；PE 只从这个固定相对路径读公钥，**不会相信信封里自报的公钥**，且跨模式使用会被拒绝。

---

## 6. `optimize` —— 优化目录工具

```text
optimize import-dismpp --data <Data.xml> --out <dismpp-catalog.yaml>
optimize check --catalog <清单.yaml>
optimize audit [--root <manifests/optimize>]
```

| 子命令 | 做什么 |
|---|---|
| `import-dismpp` | 把 Dism++ 导出的优化数据（`Data.xml`）转换成 DesktopOps 的优化清单 yaml（当前仓库的 `manifests/optimize/dismpp-catalog.yaml` 就是这样生成的，别手改） |
| `check` | 校验一份优化清单：重名重复、未登记的目标重叠等会报错；示例：`--catalog manifests/optimize/dismpp-catalog.yaml`、`manifests/optimize/xiaoyuer-catalog.yaml` |
| `audit` | 按 Win7/8/8.1/10/11 版本审计 `manifests/optimize` 下的可见项重名与未登记目标冲突 |

---

## 6.1 `cleanup` —— 垃圾清理

```text
cleanup scan [--catalog <dir>]
cleanup run  --categories <id,id> [--apply --confirm <id,id>] [--catalog <dir>]
```

| 子命令 | 做什么 |
|---|---|
| `scan` | 只读扫描 `manifests/cleanup/` 清单中的可清理项与预计空间（不删除任何文件）；输出包含默认勾选与是否需确认 |
| `run` | 默认 dry-run 只报告预计释放量；加 `--apply` 才真实执行，需二次确认的项（`requiresConfirmation: true`）必须同时列入 `--confirm` |

清单来源：`dismpp-cleanup.yaml`（临时文件/缓存/日志/更新组件/系统还原点）、`xiaoyuer-cleanup.yaml`（常用垃圾清理：回收站与最近记录、右键新建残留、清除此电脑第三方快捷方式）与 `desktopops-cleanup.yaml`（WPS 旧版残留、桌面失效快捷方式、截图目录、内核诊断残留、Prefetch、驱动仓库旧驱动包、被取代的 Appx 旧包）。低/中风险项默认勾选，高风险项不默认勾选且必须确认；`pythonScript` 项由内置 Python 运行时执行 `<catalog>/scripts/cleanup_ops.py`，运行时或压缩包缺失时 fail-closed。

示例：`cleanup scan`；`cleanup run --categories dp-temp-user,xy-recent-items`；`cleanup run --categories dp-temp-user,xy-recycle-bin --apply --confirm xy-recycle-bin`；`cleanup run --categories do-prefetch-cache --apply --confirm do-prefetch-cache`。清单字段见 [manifests-schema.md](manifests-schema.md) 5.4。

---

## 6.2 `tools` —— 小工具（重装后执行）

```text
tools list [--catalog <dir>]
tools run  --tool <id> [--apply --confirm] [--catalog <dir>] [--face <字体> --size <磅> --bold true|false | --action restore]
```

| 子命令 | 做什么 |
|---|---|
| `list` | 列出 `manifests/tools/` 声明的小工具（当前含 `profile-relocation`、`theme-unlock`、`mactype`、`oldnewexplorer`、`font-changer`、`theme-download`；当前清单暂无 `kind: python` 条目） |
| `run` | 默认 dry-run；加 `--apply` 才真实执行，需二次确认的工具必须同时加 `--confirm`；其余 `--key value` 作为处理器参数（如字体修改的 `face/size/bold/action`）。`kind: python` 经内置 embeddable Python 子进程执行（同一运行时也服务系统清理的 `pythonScript` 项）；`kind: download-install` 经加权选路下载并校验 SHA256 后运行安装程序；`kind: link` 打开官方页面；`kind: font-changer` 与 MacType 冲突时直接失败；`kind: profile-relocation` 按 `--action` 执行家目录迁移（`known-folders` / `full-profile` / `restore`，配合 `--target`、`--sid`、`--removeSource`），默认 dry-run 输出计划与当前状态。未注册对应 `kind` 的处理器时明确失败且不做任何系统变更 |

示例：`tools run --tool theme-unlock --apply --confirm`（下载官方 UltraUXThemePatcher 并启动向导，结束后自动探测是否 patched）；`tools run --tool font-changer --apply --confirm --face "Microsoft YaHei UI" --size 9 --bold false`；`tools run --tool font-changer --apply --confirm --action restore`；`tools run --tool profile-relocation --apply --confirm --action known-folders --target "D:\Users\hupo"`（在线迁移常用文件夹）；`tools run --tool profile-relocation --apply --confirm --action full-profile --sid S-1-5-21-... --target "D:\Users\alice"`（离线完整迁移，需 WinPE/另一管理员账户）；`tools run --tool profile-relocation --apply --confirm --action restore`。

清单字段与接口见 [manifests-schema.md](manifests-schema.md) 5.5。

---

## 7. `drivers` —— 驱动迁移

```text
drivers probe        [--manifest-root <dir>] [--out <file>]
drivers backup       --out <dir> [--dry-run | --allow-mutations] [--manifest-root <dir>]
drivers prepare      --backup-dir <dir> [--dry-run | --allow-mutations] [--no-windows-update] [--out <file>] [--manifest-root <dir>]
drivers wu-search    [--manifest-root <dir>]
drivers check-update --backup-dir <dir> [--offline] [--no-windows-update] [--out <file>] [--manifest-root <dir>]
drivers fetch        --backup-dir <dir> [--updates-root <dir>] [--dry-run | --allow-mutations]
                     [--allow-vendor-download] [--no-windows-update] [--manifest-root <dir>]
```

| 子命令 | 做什么 | 默认值 / 注意 |
|---|---|---|
| `probe` | 只读探测虚拟机与存储控制器（含证据） | 可 `--out` 写报告 |
| `backup` | 导出旧机驱动包 | 默认 dry-run；写盘必须 `--allow-mutations`；按 `manifests/drivers/backup-exclusions.yaml` 排除虚拟机/远程控制虚拟显示/虚拟网卡等不迁移的设备 |
| `prepare` | 准备迁移清单与驱动包 | 若检测到 Intel VMD / AMD RAID 但备份里找不到匹配阵列驱动，会守门阻断；`--no-windows-update` 跳过 WU 候选；`--out` 写准备报告 |
| `wu-search` | 只读查询 Windows Update 驱动候选 | 按 `manifests/drivers/wu-driver-filters.yaml` 过滤（当前屏蔽 AMD/NVIDIA 显卡驱动） |
| `check-update` | 只读比对备份驱动与官方更新源的最新版本 | `--offline` 跳过网络仅用备份；`--no-windows-update` 跳过 WU 源；`--out` 输出 JSON 比对结果。更新源由 `manifests/drivers/vendor-sources.yaml` 驱动（当前启用 Microsoft Update Catalog，其余厂商源默认禁用） |
| `fetch` | 按官方更新源决策并下载新版驱动包 | 默认 dry-run 只输出决策；真实下载需同时传入 `--allow-vendor-download --allow-mutations`，下载的驱动包必须校验 SHA-256（清单未钉住哈希则回退备份）。默认输出到备份目录同级的 `DesktopOpsDriverUpdates`（`--updates-root` 可覆盖），并写入决策报告 `driver-decision-report.json`；音频伴侣/音效组件按 `manifests/drivers/audio-companion.yaml` 延后到首登安装，路径分类结果写入 `D09b` 离线驱动目录 |

---

## 8. 常见问题

| 现象 | 原因与处理 |
|---|---|
| 退出码 2 + 打印用法 | 参数写错、缺 `--dry-run/--allow-mutations` 或同时写了；对着上面的表改 |
| `目标主机未指定` / 拒绝本机 | 没给 `--target`，或给了本机地址；远程命令不接受本机 |
| `凭据不存在` | 先跑 `scripts\vm-credential.ps1 -Name <名字>`，并注意要用**同一个 Windows 用户**（DPAPI CurrentUser） |
| `--approve` 后步骤仍 Skipped | 清单里该项 `approved: false`，或审批前缀没匹配到步骤 ID |
| `pe-guided` 直接退出 | 不在 WinPE（NotPe），或没提权（Guard），或计划/确认串不合法（fail-closed） |
| 报错 `静态口令 BCD-OVERWRITE-OK 已废弃` | 旧固定口令已作废；先运行 `deploy bcd-authorize --plan <deploy-plan.json>`（或 `pe-guided prepare --mode auto` 交互重签）再继续 |
| CNG 确认框被取消 / manual 无交互桌面 / `非交互会话无法显示 CNG 确认弹窗` | 仅 manual 人工签发会弹 CNG 保护窗口；取消不会签发也不会降级为旧口令。auto 计划请确认走静默签发（无需弹窗）；manual 请在可见桌面重跑 `deploy bcd-authorize` 或在交互会话输入预先签发的信封；退出码 2 |
| 提示“BCD 签名授权信封已过期”/“签发时间晚于当前时间”/“超过本信任锚上限” | 信封有效期上限按信任锚（人工 10 分钟、auto 无人值守 45 分钟）；重新 `deploy bcd-authorize` 签发，并检查 PE/主机系统时钟是否一致 |
| 提示计划哈希/目标磁盘/作业标识不一致或“未找到 BCD 授权信任公钥” | 计划在签名后被改过、换盘/换分区，或暂存缺 `security\bcd-trust-auto-v1.pub`（auto）/`security\bcd-trust-v1.pub`（manual），或路径含重解析点/大小不对。重新 `prepare`/`deploy bcd-authorize` 并在计划定稿后签发 |
| D09d 报“拒绝跨作业/跨计划重放”或账本写失败 | 账本已被其他 job/plan 消费，或 ESP/目标卷不可写；此时尚未执行 D09e/D10（没碰 BCD）。确认计划与作业号；同一 job+plan 重签可幂等重试，改用新作业需重新生成计划与信封 |

更多排查见 [failure-recovery.md](failure-recovery.md)。
