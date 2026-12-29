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

## 2. 镜像获取

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 填相对路径或 UNC 被拒（本地源） | 本地文件只接受绝对路径 | 换成 `D:\images\install.wim` 这种绝对路径；局域网文件走 SMB 源 |
| HTTP 地址报错 | 地址里带了用户名密码，或者不是 `http(s)://` | 换成匿名直链 |
| SHA256 不匹配 | 下载损坏或期望值填错 | 核对期望值（64 位十六进制）；不匹配时程序会立即失败且**不覆盖已有缓存**，重新获取即可 |
| 下载中断 | 网络波动 | 直接重新获取：HTTP 走 `Range/If-Range` 续传；本地/SMB 按长度和修改时间续传；取消后断点会保留 |
| 索引读取提示不支持 | 你选的是 ISO 或 `.swm` | 向导里只读缓存内的 WIM/ESD 索引；ISO 先用 `DesktopOps.Cli image inspect --iso <文件>` 探测（只读挂载、结束自动卸载） |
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
| 注册后进不了 PE | 硬重置丢了 BCD 事务日志、或选了错误设备 | 进原系统重新注册；必要时用 Windows 安装盘修复引导。启动后在 PE 里取消：见下一节 |

## 6. PE 内引导部署（`pe-guided`）

| 症状 | 原因 | 怎么办 |
|---|---|---|
| 一启动就退出（NotPe） | 不在 WinPE 里 | 确认是从注册好的 PE 引导进来的 |
| 退出（Guard） | 没提权 | 正常从 PE 钩子启动即可；手动测试时用提权终端 |
| 确认串反复报错 | 输入与四要素不完全一致（大小写敏感）或 `--discriminator` 与卷标对不上 | 对照 [security.md](security.md) 第 2 节重抄；`manual` 模式最多 3 次，超了只能重启重来 |
| `auto` 模式拒绝执行 | 计划里没固化确认串、确认串与四要素不匹配、或 PE 侧没带 `--auto` | 用 `pe-guided prepare --mode auto --confirm-token ... --bcd-token ...` 重新准备计划；PE 侧确保命令带 `--auto`；v2 计划还需授权哈希匹配 |
| 部署中途失败 | 看 `deploy-result.json` 与暂存目录里的结果工件、以及各步骤的消息 | 修复原因后按 PE 内提示重试；彻底放弃就还原虚拟机快照（若是在虚拟机里） |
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
| 测试全 Skip | VM 集成测试未启用：复制 `tests/TestSettings.sample.json` 为 `TestSettings.local.json` 并设 `VmEnabled=true`、`VmHost`、`CredentialName` |
| `package.ps1` 找不到 ISCC | 装 Inno Setup 6/7，或用 `-Iscc <路径>` 指定 |

日志位置：`artifacts\logs\bootstrap-<时间戳>.log`。

## 多源获取自动切换

- 同时粘贴同一镜像的 ED2K 与磁力链接时，先并发探测候选源并按 `manifests/sources/routing.yaml` 选路；当前候选失败或超过 `noProgressSwitchSeconds` 无进度会自动切换到下一候选。
- 每个候选使用独立断点文件，切换不会破坏已下载分片；成功镜像通过校验后清理其他候选临时文件。
- 失败候选进入 `cooldownMinutes` 冷却并记录在 `ProgramData\DesktopOps\state\source-routing.json`，后续获取会降低其优先级。
- 全部候选失败时返回逐候选诊断；若 ED2K 与 BT 均无公网源，需要补充可用 HTTP/本地镜像来源。
