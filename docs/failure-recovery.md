# 故障排查与恢复指南

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下文简写为“管理员（非终末地）”。

重装系统不是“点一下就好”的操作，所以 DesktopOps 的设计是：**能演练的绝不动手，能拦住的绝不硬闯，拦不住的事先告诉你退路**。这份文档按阶段列：出了什么症状、先看哪里、怎么办、怎么回滚。

## 0. 先记住这几个“案发现场”

| 位置 | 里面有什么 |
|---|---|
| `C:\ProgramData\DesktopOps\logs\desktopops-yyyyMMdd.jsonl` | 程序自己的结构化日志（界面「日志」页同源） |
| `C:\ProgramData\DesktopOps\deploy-plans\*.json` | `deploy --plan` 生成的部署计划与证据 |
| `C:\ProgramData\DesktopOps\pe-builds\<planId>\` | PE 构建的 `plan.json` / `report.json` |
| `C:\ProgramData\DesktopOps\pe-boot\state.json` | PE 引导注册状态（`pe boot status` 读的就是它） |
| `C:\ProgramData\DesktopOps\unattend\<时间戳>\` | 导出的应答文件、差异、生成报告、外置首登脚本 |
| `C:\ProgramData\DesktopOps\security\bcd-trust-v1.pub` | 本机 CNG BCD 授权信任公钥（72 字节，仅 Administrators + SYSTEM 完全控制） |
| 暂存目录（默认 `C:\DesktopOpsPE`）的 `security\bcd-trust-v1.pub`、`deploy-plan.json` | PE 验签用的信任公钥副本与部署计划（v2 的 `bcdApproval.token` / v1 auto 的 `bcdToken` 可能含签名信封：人工锚 ≤10 分钟、auto 无人值守锚 ≤45 分钟） |
| UEFI ESP `S:\EFI\DesktopOps\bcd-approval-consumed.json` / Legacy 目标卷 `W:\DesktopOps\bcd-approval-consumed.json` | BCD 授权一次性消费账本（D09d 在 D09e/D10 之前写入；跨 PE 重启保留） |
| `--evidence <dir>` 或 `artifacts\p4b-<时间>` | `remote configure/rollback` 的 `report.json`、`report.html`、`calls\`、`journal\` |
| `artifacts\debloat-<时间>` | `remote debloat` 的证据目录 |
| `artifacts\logs\bootstrap-<时间>.log` | 开发环境引导脚本日志 |
| `docs\testing\artifacts\<时间戳>\` | 集成测试证据：`env.json`、`cases.jsonl`、`commands.jsonl`、`calls\` |
| 目标机 `C:\ProgramData\DesktopOps\state\p4b\backup` | 在线后配置的 B01 备份（回滚原点） |
| 新系统首登 `C:\ProgramData\DesktopOps\debloat\first-logon.log`、`appx-summary.json`、`optimize-summary.json` | 首登 AppX 删除与去臃肿优化的结果（`via=system-task` 表示已走 SYSTEM 计划任务；`remaining` 非空说明仍有残留） |
| 新系统首登 `C:\ProgramData\DesktopOps\optimize\first-logon.log`、`summary.json` | 优化目录分块执行日志与最终完成标记（`chunk done` / `all done` / `failed`） |
| 暂存目录（默认 `C:\DesktopOpsPE`）与 `X:\DesktopOps` | PE 部署结果 `deploy-result.json` 等 |

命令行退出码先记住：`0` 成功；`1` 执行失败；`2` 参数/环境错误（含“必须以管理员（Windows 系统权限，非终末地）运行”的 C09 硬阻断）。

## 1. 启动与环境自检

| 症状 | 先看哪里 | 怎么办 |
|---|---|---|
| 启动就弹 UAC，拒绝了进不去 | 没有日志 | 重新运行并同意 UAC。主程序清单写死要管理员（Windows 系统权限，非终末地） |
| 自检「操作系统」失败 | 自检提示里的 Build 号 | 需要 Windows 10 1809（17763）或更高、64 位 |
| 自检「DISM 工具」失败 | 系统目录有没有 `dism.exe` | 修复系统组件或换一台系统完好的机器 |
| 自检「缓存磁盘空间」失败/警告 | 提示里的可用空间 | 低于 2 GB 是失败：清磁盘；2–10 GB 是警告：能跑但建议留 10 GB 以上（大镜像需要更多空间） |
| 自检「缓存/日志目录可写」失败 | `C:\ProgramData\DesktopOps\` 的权限 | 用管理员（Windows 系统权限，非终末地）账户运行，或检查安全软件是否拦截了目录创建 |
| 自检「网络适配器」警告 | — | 只是警告；继续用本地文件或 SMB 共享即可，HTTP 源会不可用 |
| 点关闭按钮后界面停顿一下（最多约 5 秒） | 正常：窗口关闭由 `WindowShutdownCoordinator` 接管，先做一次有界清理（取消启动初始化、释放服务/日志/Python 运行时） | 最多等 **5 秒**就会完成收尾并关窗；即使清理超时或抛异常也照样关闭，不会卡死。重入点关闭不会重复清理；清理超时会取消未完成的任务，其异常已被观察，不会弹未处理异常。若关心初始化已取消：下次启动会重新初始化，日志 sink 已释放后的即发即忘写入会被静默丢弃，不会写坏文件。系统外部强制关机/重启不保证触发窗口关闭事件 |

## 2. 镜像获取

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 填相对路径或 UNC 被拒（本地源） | 本地文件只接受绝对路径 | 换成 `D:\images\install.wim` 这种绝对路径；局域网文件走 SMB 源 |
| HTTP 地址报错 | 地址里带了用户名密码，或者不是 `http(s)://` | 换成匿名直链 |
| SHA256 不匹配 | 下载损坏或期望值填错 | 核对期望值（64 位十六进制）；不匹配时程序会立即失败且**不覆盖已有缓存**，重新获取即可 |
| 下载中断 | 网络波动 | 直接重新获取：HTTP 走 `Range/If-Range` 续传；本地/SMB 按长度和修改时间续传；取消后断点会保留 |
| 索引读取提示不支持 | `.swm` 拆分镜像仍不支持；ISO 内部缺少 `sources\install.wim`/`install.esd`、或为 Linux/PE/XP 旧介质，或 ISO 挂载失败 | WIM/ESD/ISO 均可读取索引：ISO 会自动只读挂载定位安装映像并在 `finally` 卸载；按界面给出的具体原因换镜像。也可用 `DesktopOps.Cli image inspect --iso <文件>` 单独探测（只读挂载、结束自动卸载） |
| 缓存占满磁盘 | 镜像都存了一份 | `DesktopOps.Cli image cache list` 查看，`image cache clean --iso-sha256 <哈希>` 或 `--all --yes` 清理 |

## 3. `unattend.xml` 生成与导出

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 第 7 步不让生成 | 校验器拦下了（账户/设备名/加域/网络某段有问题），会在字段旁内联提示 | 按提示改；例如“随机设备名 + 加域”互斥，必须二选一 |
| 预览里看不到密码 | 默认遮蔽成 `******` | 勾“显示密码明文” |
| 导出目录里没有 `unattend.xml` | 生成被校验失败，或目录权限问题 | 看生成报告与日志；重新生成 |
| 想改已导出的内容 | 导出是快照 | 回向导改选项重新导出，不要手改导出文件 |

**回滚**：直接删除 `C:\ProgramData\DesktopOps\unattend\<时间戳>\` 目录即可；它还没被应用到任何系统。

## 4. 部署计划（`deploy --plan`）

| 症状 | 说明 | 怎么办 |
|---|---|---|
| 计划被阻断 | 输出里会逐条列“阻断原因”，对应规则 ID（C01–C09 / R01–R06 / P01–P06） | 对照 [security.md](security.md) 第 3 节修：多 ESP 用 `--esp <盘>:<分区>`；磁盘非 GPT 或非 UEFI 先换方案；容量不足换分区；非管理员（Windows 系统权限，非终末地）则用管理员（非终末地）终端重跑（退出码 2） |
| “目标为当前运行系统盘” | C04：规划态只是警告 | 规划阶段可继续；真到 PE 执行时这条会阻断，别对着正在跑的系统盘部署 |
| 缓存条目校验失败 | C08：缓存元数据或文件哈希不一致 | 删掉对应缓存条目重建（`image cache clean`） |
| 探测中断 | 看输出里的退出码与提示 | 只读探测不写盘，直接重跑；确认目标机可达、WinRM 与凭据可用 |

**回滚**：无。计划只是本地 JSON，删掉 `deploy-plans\` 下对应文件即可。

## 5. 定制 PE 与引导注册

| 症状 | 原因 | 怎么办 |
|---|---|---|
| `pe build` 被阻断 | 输出列出原因：不是 FirPE 结构（卷标、`BOOT/11PEX64.WIM`、`BOOT/BOOT.SDI`、`BOOT/BCD` 缺失或 WIM 小于 512 MB） | 换一份符合 `manifests/pe/firpe.yaml` 结构的合法 FirPE ISO；确认用法参数 `--source/--output` |
| `pe build` 报 DISM 失败 | 挂载/复制失败，常见于未提权或空间不足 | 用管理员（Windows 系统权限，非终末地）终端运行；看 `pe-builds\<planId>\report.json`；清理输出目录重试。**源 ISO 只读，没被改过**，原始 ISO 可继续用 |
| `pe boot register` 失败 | 暂存目录不在系统盘、BCD 写入失败、缺少 `--allow-mutations` | 默认暂存 `C:\DesktopOpsPE`（必须在系统盘）；加 `--allow-mutations`；已存在旧注册时加 `--force`。`pe boot status` 可看当前状态 |
| 误注册了引导 | — | 重新开机前执行 `DesktopOps.Cli pe boot unregister --allow-mutations`；之后 `pe boot status` 确认“待执行 bootsequence：无、加载器条目：无” |
| App 写入 BCD 授权/注册引导失败 | 自动模式使用独立自动机器密钥 `DesktopOps-BcdApproval-Auto-v1` 静默签发（无 CNG 弹窗）；失败时不写部分授权、不注册引导 | 查看界面/日志错误并重试；若切换到 manual 模式或手动运行 `deploy bcd-authorize --plan <暂存目录>\deploy-plan.json`，则会走 CNG 高保护窗口（需人工输入保护密码并允许）。写入 BCD 前执行中心仍会再次确认；已写入可在执行中心点“取消本次引导”撤销 |
| 注册后进不了 PE | 硬重置丢了 BCD 事务日志、或选了错误设备 | 进原系统重新注册；必要时用 Windows 安装盘修复引导。启动后在 PE 里取消：见下一节 |

## 6. PE 内引导部署（`pe-guided`）

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 一启动就退出（NotPe） | 不在 WinPE 里 | 确认是从注册好的 PE 引导进来的 |
| 退出（Guard） | 没提权 | 正常从 PE 钩子启动即可；手动测试时用提权终端 |
| 确认串反复报错 | 输入与四要素不完全一致（大小写敏感）或 `--discriminator` 与卷标对不上 | 对照 [security.md](security.md) 第 2 节重抄；`manual` 模式最多 3 次，超了只能重启重来 |
| `auto` 模式拒绝执行 | 计划里没固化确认串/`BCDSIG-v1` 签名信封、确认串与四要素不匹配、信封过期或与计划不匹配、或 PE 侧没带 `--auto` | 自动模式直接重新 `pe-guided prepare --mode auto ...`（静默重签，无需 CNG 弹窗；非交互会话也可用），或对已有 auto 计划跑 `deploy bcd-authorize --plan <计划文件>`；PE 侧确保命令带 `--auto`；v2 计划还需 `Authorization` 哈希匹配 |
| 提示 `静态口令 BCD-OVERWRITE-OK 已废弃` | 旧固定口令已作废（任何入口都不再接受） | 不要改回旧串或手改计划；运行 `deploy bcd-authorize --plan <计划文件>` 重新签发 `BCDSIG-v1` 信封，或重新 `pe-guided prepare --mode auto` |
| CNG 弹窗取消 / 无交互桌面 / “非交互会话无法显示 CNG 确认弹窗” | 仅 `manual` 人工签名路径会弹 CNG 高保护窗口；信封没有签发时不会降级为旧口令 | 自动模式（`--mode auto`、App 自动准备/注册、`deploy bcd-authorize` 自动签发）使用独立自动密钥静默签发，非交互会话也可用，不需要处理 CNG 弹窗。人工模式请在可见交互桌面运行 `deploy bcd-authorize`：首次建钥需在“此应用需要创建加密密钥”窗口设置并确认保护密码后点“确定”，之后每次签发在“需要凭据”窗口输入该密码并点“允许”；纯远程/服务/重定向会话必须传入预先签发好的信封或改用自动模式，否则退出码 2 |
| 提示“BCD 授权信封已过期”/“签发时间晚于当前时间超过 2 分钟”/“超过本信任锚上限” | 信封 TTL 上限按信任锚（人工 10 分钟、auto 无人值守 45 分钟）；过期、系统时钟不一致或用了更长 TTL 的信封 | 重新 `deploy bcd-authorize` 签发（auto 在注册引导时静默重签；人工在 PE 启动前 10 分钟内签），并核对主机/PE 时间 |
| PE 报“auto 模式计划缺少 bcdApproval 签名授权信封”/“计划校验失败”，但主机端 `C:\DesktopOpsPE\deploy-plan.json` 里明明有信封 | PE 命中的是**介质卷上的计划书容灾副本** `<介质卷>\DesktopOpsPE\deploy-plan.json`：它写于 prepare（签名之前），签名后没同步就仍是旧的一份 | 用当前版本重跑一次「准备 → 确认 → 重启进 PE」即可（注册引导时会自动刷新容灾副本，PE 定位也会取最后写入最新的一份）；急着重试可在进 PE 前删掉介质卷上那份 `DesktopOpsPE` 旧副本 |
| 提示“计划哈希不一致”/“目标磁盘/分区与当前计划不一致”/“作业标识（jobId）不一致”或签名失败/keyId 不一致 | 签名后计划被改过、换盘/换分区/换作业，或信任公钥不是签发该信封的密钥 | 先让计划定稿，再 `deploy bcd-authorize` 重签；确认使用了同一台机器/同一个 `security\bcd-trust-v1.pub`，不要手工替换信任文件 |
| 提示“未找到 BCD 授权信任公钥”/“信任公钥无效”/“重解析点” | 暂存缺少 `security\bcd-trust-auto-v1.pub`（auto）或 `security\bcd-trust-v1.pub`（manual），文件尺寸不对/不是合法 P-256 公钥，或文件/目录链含符号链接/目录联接 | 自动模式重新运行 `pe-guided prepare --mode auto`（会静默签发并暂存自动信任公钥）；人工模式重新运行 `deploy bcd-authorize` 或 `prepare`；确认暂存目录及上级目录不是 junction/符号链接；确认 `icacls` 收紧 ACL 未被安全软件拦截（失败会直接报错，不会继续） |
| D09d 报“拒绝跨作业/跨计划重放” | 消费账本 `S:\EFI\DesktopOps\bcd-approval-consumed.json`（UEFI）或 `W:\DesktopOps\bcd-approval-consumed.json`（Legacy）已有**其他** `jobId`/计划哈希的记录 | 该阶段在 D09e/D10 之前，**还没有碰 BCD**。同一 job+plan 中断重试幂等允许；换作业/换计划必须重新生成计划并签发新信封（不要手删账本；确需重置请按快照/恢复流程并知晓审计记录会丢失） |
| D09d 报账本写入失败（fail-closed） | 账本所在卷不可写（ESP/目标卷未分配盘符、只读、空间/权限问题） | 当步已阻断在 D09e/D10 之前，不修改引导；先按 D09/D03 步骤消息排查 ESP/目标卷写权限与剩余空间，再对同一计划重试 |
| 部署中途失败 | 看 `deploy-result.json` 与暂存目录里的结果工件、以及各步骤的消息 | 修复原因后按 PE 内提示重试（同 job+plan 账本幂等）；彻底放弃就还原虚拟机快照（若是在虚拟机里） |
| 部署中突然断电/硬停机 | 属于最坏情况 | 不要强行继续：用快照回滚，或重新进 PE 再跑一次（方案 R 会重新分区目标 Windows 分区）。**执行前务必先做快照/备份**，这一阶段没有自动回滚 |
| 删掉了镜像又格式化 | 镜像正好位于被格式化的分区 | 部署链 D08a 已在格式化前把整个介质目录复制到非目标固定分区（要求剩余空间 > 镜像 + 1 GB）；若空间不够会失败，需腾空间或换把 ISO 放别处 |
| 部署后开机报 `0xc000000f` | 旧 ESP 的 BCD 指向了已格式化系统 | 部署链 D09e 在 UEFI 下会先删旧 BCD 再 `bcdboot` 重建；如果仍出现，用安装盘重建引导或回滚快照 |
| 想彻底取消这次 PE 引导 | — | 在 PE 或原系统里：`pe boot unregister --allow-mutations`（若在 PE 卸载，执行后重启不会再进 PE） |

**回滚**：分区、格式化、Apply-Image、BCD 重写**不会自动回滚**。执行前请做虚拟机快照或重要数据备份；恢复靠快照还原或重装。

## 7. 在线后配置（`remote configure` / `rollback`）

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 退出码 2，提示必须二选一 | 没写或同时写了 `--dry-run` / `--allow-mutations` | 只留一个；不确定就先 `--dry-run` |
| 红线步骤显示 Skipped | 没 `--approve`，或清单里 `approved: false` | 加 `--approve <步骤ID>`（可多次、支持前缀）；软件/驱动/卸载类的批准也在对应清单项里 |
| 某步失败 | 看 `--evidence` 目录的 `report.json` 与 `calls\`；终端会提示 journal 位置 | 修复后直接重跑：同 profile + target 已完成步骤自动跳过；想从头来加 `--force` |
| 想回滚 | — | `DesktopOps.Cli remote rollback --target <主机> --allow-mutations`（先 `--dry-run` 看看）；它消费目标机 B01 备份。注意：已写入注册表之外的副作用（如服务重启）不会撤销 |
| secedit 生效后账户策略变了 | 正常现象：密码长度/复杂度/锁定策略立即生效 | 用 rollback 还原，或提前把 `security-baseline.yaml` 的阈值调成你能接受的 |
| WinRM 连不上 | 目标未开 WinRM、TrustedHosts 未配置、凭据没登记 | 按 [security.md](security.md) 第 5.1 节与 [cli-reference.md](cli-reference.md) 处理；修改本机 TrustedHosts 属环境红线，自己确认后手动改 |

## 8. 去臃肿与驱动

| 症状 | 原因 | 怎么办 |
|---|---|---|
| `debloat` 中途停止 | 守门链在某阶段停下 | 修复后重跑；已完成的阶段可以用 `--only` 单独重验 |
| 首登/去臃肿 SYSTEM 任务结果文件没写出来（结果缺失或 JSON 损坏） | 内层任务脚本在写结果文件时失败（例如磁盘/权限异常）；现在会先写入 `result-write-failed: ...` 到结果 errors | 不再傻等整个超时：外层每 2 秒轮询，发现“任务已开始过且已结束（非 Queued/Running）但结果不可用”就会在几秒内判定 `Fallback`，回退到管理员原地执行同一阶段；若一直 Running 到总超时才停止任务（最多等 10 秒确认停下）再删除任务并回退，避免 SYSTEM 任务还在跑时重复并发执行。检查 `C:\ProgramData\DesktopOps\debloat\first-logon.log`、`*-result.json` 与外层结果的 `errors`/`warnings`（内外层错误会合并透传，`inner-result-missing` 等标记可见） |
| 首登脚本日志写失败或优化 summary 写失败 | 以前是静默 `catch {}`，现在不会完全无声 | 脚本日志写失败会向 stderr 输出 `log-write-failed: ...`（去臃肿为 `Protect-Log`，优化为 `Opt-Log`，OEM 为 `Oem-Log`，免疫为 `Imm-Log`），首登协调器用 `*>>` 收进日志；优化 `summary.json` 写失败记 `summary-write-failed` 警告并写日志，不阻断其它项 |
| Defender 没停用 | 开启篡改保护，策略被拒绝并还原 | 在安全中心手动关闭篡改保护后重跑；引擎已读回并如实报告 |
| `drivers backup`/`prepare` 守门阻断 | 检测到 Intel VMD / AMD RAID，但备份里找不到匹配的阵列驱动 | 先把对应阵列驱动放进备份，再跑 `prepare`，否则新系统可能认不到硬盘 |
| `drivers prepare` 默认不下载 | 没有 `--allow-mutations` | 先 `--dry-run` 看计划，再加 `--allow-mutations` |
| `drivers fetch` 只输出决策未下载 | 默认 dry-run，或只传了 `--allow-mutations` 没传 `--allow-vendor-download` | 先用 `drivers check-update` 核对版本，再加 `--allow-vendor-download --allow-mutations`；清单未钉住 SHA-256 的驱动包会回退使用备份 |
| `drivers fetch` 报找不到 `driver-backup.json` | `--backup-dir` 不是有效备份目录 | 先执行 `drivers backup --out <目录> --allow-mutations` |
| `drivers check-update` 无结果或很慢 | 离线环境、官方源不可达或 WU 查询超时 | 加 `--offline` 仅用备份；或加 `--no-windows-update` 跳过 WU 源；`--out` 可保留 JSON 比对结果 |

## 9. 软件安装

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 打开页面长时间显示“正在检测…” | 最新版本查询需要访问 GitHub Release / winget / 官方源，受网络和镜像速度影响 | 探测已并行并做并发限制；GitHub Release / winget 版本结果缓存 20 分钟，等待或点「刷新状态」重试。已安装状态只读注册表、Appx 与 `detect.filePaths` |
| 明明已安装却显示未安装，或版本不对 | 条目缺少匹配规则；无卸载项工具可能没配文件检测，或文件路径不在当前用户目录下 | 在 `manifests/software/catalog.yaml` 对应条目的 `detect` 中补 `displayNamePatterns` / `publisherPatterns` / `appxName`；无注册表卸载项的 CLI 工具可补 `detect.filePaths`（注意它按运行进程的 `%USERPROFILE%` 解析，且版本会显示未知） |
| `一键更新` 提示没有可更新项 | 当前没有“已安装且最新版本更高”的条目；纯 `detect.filePaths` 命中（如 Scoop、`ww`）版本未知，本来就不参与更新 | 先看卡片是否显示“已安装但版本未知”：这是正常设计，不是坏了。其它条目无法解析最新版本时可手动下载或点「打开官方页面」 |
| 更新/一键更新失败 | 下载失败、需要交互的安装器或安装退出码非成功 | 看卡片状态与日志；可单独重试该软件。确认后逐个执行，不会自动重启，请先保存工作 |
| 配源提示已写入，但 pip 实际没走所选国内源 | 环境变量 `PIP_INDEX_URL` 设置了更高优先级的“调度令”，pip 会优先听它而不是 pip.ini 里的 `global.index-url`（pip 官方优先级：命令行 > 环境变量 > 配置文件） | 程序在 `kind: pip` 和 `postInstall.sourceMirrors` 配源消息里都会提醒这一点。确认要用镜像源时，临时清除 `PIP_INDEX_URL`（`Remove-Item Env:PIP_INDEX_URL`）后**新开终端**再执行 pip |
| 卸载后仍显示已安装，或提示卸载失败 | 注册表/Appx 卸载走了交互向导；包管理器卸载退出码非 0，或复核（`pip show` / `uv tool list`）仍找到该包 | 系统卸载按向导完成后点「刷新状态」。`uv`（pip 安装）手动试 `python -m pip uninstall -y uv`；`ww` 手动试 `uv tool uninstall ww-manager`（是包名不是 `ww`）；`uv` 若当初是 WinGet 装的，优先用 WinGet 卸载。卡片卸载只对支持项显示；Scoop 本体没有卡片卸载按钮 |
| 卸载提示“仅支持手动卸载” | 该条目只靠 `detect.filePaths` 识别且没有声明 `uninstall` 规则（典型是 Scoop 本体） | 卡片不显示卸载按钮是预期行为，不会误报“未检测到”；按卡片说明手动处理：Scoop 包用 `scoop uninstall <包名>`，Scoop 本体用 `scoop uninstall scoop` 并按提示确认 |
| 想手动卸掉 Scoop | Scoop 本体卸载会连同所有经 Scoop 安装的应用一起清理，程序因此不提供一键自动卸载 | 只删某个包用 `scoop uninstall <包名>`。确实要连 Scoop 本体和所有 Scoop 应用一起卸，才在终端手动执行 `scoop uninstall scoop` 并按提示输入 `y`；操作前确认没有还要保留的软件或配置 |
| 卸载/更新想恢复 | 软件安装/更新/卸载不会自动回滚 | 重新通过卡片安装旧版本或从官方渠道获取；卸载前请确认已保存工作 |
| 配源结果写着“实测胜出” | 正常：程序真的对候选源做了探测/测速，按延迟与吞吐加权（CN 优先）选出最优镜像 | 无需处理；可在安装结果/日志里看到选中的源 URL（已脱敏） |
| 配源结果写着“未实测降级排序” | 测速器不可用或被跳过，**没有真的测过速**，只按默认/历史顺序降级排序选了源 | 若实际下载慢或失败，检查网络/探测超时后重试或手动刷新；该标签明确表示“未实测”，别当成实测结果 |
| 配源结果写着“实测失败回退官方源” | 所有非官方镜像都探测失败，或未配置可用镜像，兜底回退到官方源 | 检查网络、企业代理/防火墙是否拦截镜像探测；官方源可兜底但可能更慢；排查后重新安装/配源即可 |
| 清单报 `install.timeoutMinutes 必须在 1-240：...` | 清单里一个或多个条目的超时值不在 1–240（现在会在加载时**把全部非法项列出来**，不是装到一半才失败） | 按报错里的 `id: 值` 逐个改成 1–240；改完后软件安装页/首登软件页会自动可用；若页面显示目录不可用，说明清单仍未通过校验（按钮已禁用，避免装一半失败） |
| 清单报 `api.url 模板非法（…）` / `api.headers 模板非法（…）` | `download.type: api` 的 URL 或请求头值里出现了不支持的占位符、未闭合的 `{md5(`、未配对的 `{` `}`，或 headers 含 CR/LF、`Host` / `Content-Length` | 只允许 `{timestamp}`（Unix 秒）、`{timestamp_ms}`（Unix 毫秒）、`{nonce}`（16 位小写 hex）、`{md5(inner)}`（可嵌套，深度上限 8），其余字符不要使用花括号；改完清单后重新打开页面确认目录恢复可用 |
| 下载 `api` 条目提示 `官方下载入口请求超时（host，20 秒）` 或 `官方下载入口返回 HTTP ...` | 官方接口网络不通、被代理/风控拦截，或请求头里的签名参数已过期/规则变化（例如 `timestamp` / `sign` 不匹配） | 检查网络与代理；用 UA `DesktopOps/0.2` 手动请求 `download.url` 展开后的地址，核对清单里的 `headers`、`method`、`body` 与官方当前请求一致；日志 `software.download.apiAttemptFailed` / `apiRetry` 可看到两次尝试 |
| 下载 `api` 条目提示 `未能从官方下载入口解析到有效地址（host）` | 接口响应结构变了、正则没匹配上，或抽出的链接不是 HTTPS 绝对地址 | 用 UA `DesktopOps/0.2` 请求官方入口核对响应文本与清单里的 `extractRegex`（第 1 个捕获组必须是 `https://` 开头的直链）；排查时不要把带 `auth_key` / `sign` 的完整签名 URL 贴到日志或 Issue |
| `api` 条目首次下载失败但随后自动成功 | 短时效签名过期（如 `auth_key` 约 60 秒）或首轮候选线路失败，程序自动重新解析并重试了一次 | 正常兜底路径，无需处理；日志里有 `software.download.apiRetry` 告警。若两次都失败会带出最终错误，稍后重新点击下载即可 |
| 卡片没有“下载”按钮但条目要手动下载 | 条目是 `download.type: manual`（仅给官方页面入口）或缺少 `extractRegex` / 被清单校验拦下导致目录不可用 | 看卡片状态与页面顶部错误：`api` 条目必须同时有 `url` 与 `extractRegex`；`manual` 条目若配了 `url` 会显示“打开官方页面”按钮 |

## 10. 系统清理与内置 Python

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 进入页面一直停在扫描中 | 扫描在后台线程只读统计全部清理项，包含文件枚举与 Python 子进程扫描 | 首次运行或系统盘文件较多时等待完成；可取消后重试。若日志出现 `python.extract-failed` / `python.probe-failed`，按下一行检查内置 Python |
| Python 清理项全部失败（解压/探测失败） | 发布目录缺少 `assets\python\python_embed_3153.zip`，或 `C:\ProgramData\DesktopOps\python\3.15.3` 无法写入/被拦截 | 确认发布目录包含 `assets/python` 与随包 Python 压缩包；用管理员运行；检查安全软件是否拦截 ProgramData；删除损坏的 `python\3.15.3` 后重试 |
| 某项清理提示跳过或部分成功 | 文件被占用、目标为不存在的路径或重解析点（占用/个别失败计入 skipped） | 关闭占用程序后重试；跳过的文件不会强行删除 |
| 旧驱动包清理失败 | `pnputil` 需要管理员权限，当前设备引用的驱动不会被删除，且不使用 `/force` | 用管理员运行；先创建系统还原点；失败项可在设备管理器或厂商安装包中重新安装驱动 |
| Appx 旧包清理失败/未清理 | 包被占用、属于框架/资源/不可移除包，或同 family+arch 没有更高版本 | 关闭相关应用后重试；被移除旧包可由应用商店或应用更新重新部署 |
| 高风险项未勾选/CLI 未执行 | 高风险项默认不勾选，执行时必须二次确认；CLI 需同时传入 `--apply --confirm <id>` | 确认风险后手动勾选；CLI 参考 `cleanup run` 示例。删除不可恢复，建议先创建系统还原点 |

## 11. 小工具

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 字体修改被阻止 | 检测到已安装 MacType，二者存在冲突 | 先在界面中卸载/关闭 MacType 再修改字体；或直接跳过字体修改 |
| 字体修改效果不满意 | 修改的是系统界面字体，影响标题栏/菜单/消息框等 | 使用「恢复上次字体备份」；原始字体备份保存在 `C:\ProgramData\DesktopOps\tools\font-changer-backup.json` |
| 主题解锁/美化异常 | 第三方主题或 patched 系统文件与 Windows 更新冲突 | 重大更新前切回默认主题并卸载 UltraUXThemePatcher；操作前创建系统还原点。相关第三方软件不随本项目分发 |
| 家目录迁移报错 | 目标与当前家目录/系统目录重叠、尝试在线迁移当前配置文件，或备份缺失 | 在线迁移只用 `known-folders`；完整迁移 `full-profile` 需在 WinPE 或另一管理员账户下执行；按提示更换目标目录或先执行一次迁移生成备份 |

## 12. 开发环境与构建

| 症状 | 怎么办 |
|---|---|
| `bootstrap.ps1` 提示执行策略 | 用 `powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1` |
| UAC 被取消 | 重新执行并同意；取消时脚本退出码为 2 |
| winget 不可用 | 脚本会自动回退到官方 `dotnet-install.ps1`；还不行就手动装 .NET 10 SDK 到 `packages\dotnet\` 后用 `-Offline` |
| 离线模式缺包（「需人工」） | 看脚本输出的缺失路径；按 [README-ENVIRONMENT.md](../README-ENVIRONMENT.md) 第 4 节准备 |
| VS 显示「需人工」 | 不影响构建；要 MSIX/设计器再装工作负载 |
| 发布版启动崩溃 `0xC000027B` | 发布目录缺 `.xbf` 或 `.pri`；确认 `DesktopOps.App.csproj` 的 `CopyWinUIResourcesToPublish` 目标生效，重新 `dotnet publish` |
| 测试全 Skip | VM 集成测试默认不连 VM：需同时启用 VM 设置（`tests/TestSettings.local.json` 的 `VmEnabled=true` 或 `DESKTOPOPS_TESTSETTINGS__VMENABLED=true`）**并且**显式设置 `DESKTOPOPS_RUN_VM_TESTS=1`（先用一次性快照 VM 开机并打快照） |
| `package.ps1` 找不到 ISCC | 装 Inno Setup 6/7，或用 `-Iscc <路径>` 指定 |

日志位置：`artifacts\logs\bootstrap-<时间戳>.log`。

## 多源获取自动切换

- 同时粘贴同一镜像的 ED2K 与磁力链接时，先并发探测候选源并按 `manifests/sources/routing.yaml` 选路；当前候选失败或超过 `noProgressSwitchSeconds` 无进度会自动切换到下一候选。
- 每个候选使用独立断点文件，切换不会破坏已下载分片；成功镜像通过校验后清理其他候选临时文件。
- 失败候选进入 `cooldownMinutes` 冷却并记录在 `ProgramData\DesktopOps\state\source-routing.json`，后续获取会降低其优先级。
- 全部候选失败时返回逐候选诊断；若 ED2K 与 BT 均无公网源，需要补充可用 HTTP/本地镜像来源。
