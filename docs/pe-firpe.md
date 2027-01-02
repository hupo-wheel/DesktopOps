# PE 与 FirPE 集成说明

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下文简写为“管理员（非终末地）”。

## 1. 一句话分工

**FirPE 负责把 PE 跑起来，DesktopOps 负责在 PE 里把系统装好。**

DesktopOps 不自带、不下载任何 PE 镜像。它只做两件事：往用户自己准备的一份合法 FirPE ISO 里“挂钩子”，以及进入 PE 后接管安装流程。

FirPE 项目地址：<https://github.com/FirPE-Team>（官网：<https://firpe.cn/>）。本项目与 FirPE 项目**没有任何官方关联**。

## 2. 为什么能接管 FirPE

FirPE 的 `pecmd.ini` 内置了一套分阶段钩子约定：每个阶段执行 `%WinDir%\hooks\<stage>.cmd`。`onBootFinished` 是最后阶段，晚于默认共享口令设置，最适合把控制权交出来。

DesktopOps 注入的钩子就是 `manifests/pe/assets/onBootFinished.cmd`，它在 PE 启动收尾时调用：

```text
DesktopOps.Cli.exe pe-guided --auto
```

此后一切按预先写好的部署计划执行。

## 3. 怎么认出一份合法的 FirPE

`manifests/pe/firpe.yaml`（kind: `pe.source`）用**结构指纹**识别，不靠版本号硬编码：

| 约束 | 当前值 |
|---|---|
| 已适配版本（记录用途） | `2.1.1` |
| 卷标匹配（忽略大小写） | `(?i)^FIRPE` |
| 必备文件 | `BOOT/11PEX64.WIM`、`BOOT/BOOT.SDI`、`BOOT/BCD` |
| 源 WIM | `BOOT/11PEX64.WIM`，索引 1，体积至少 512 MB |
| 提取项 | `BOOT/11PEX64.WIM`、`BOOT/BOOT.SDI` |
| 注入钩子阶段 | `onBootFinished` |

FirPE 出新版导致结构有差异时，优先改这份清单，而不是改代码。

## 4. PE 构建：`pe build`

```powershell
DesktopOps.Cli pe build --source <FirPE.iso> --output <输出目录> [--payload <目录>] [--manifest-root <目录>] [--allow-mutations]
```

- **默认 dry-run**：只生成构建计划，写到 `C:\ProgramData\DesktopOps\pe-builds\<planId>\plan.json`，打印“构建计划”（Provider、源 ISO、源卷标、镜像索引、源 WIM 大小、输出目录、提取项、注入项）。
- **加 `--allow-mutations`** 才真正提取 WIM 副本、注入钩子和载荷，产出 `report.json`（含输出 WIM 路径与 WIM 的 SHA256）。
- **源 ISO 只读**，无论成功失败都不会被修改；失败时重来即可。
- 被阻断时输出会逐条列出原因（卷标不符、缺文件、WIM 太小、参数不对等）。
- 需要管理员（Windows 系统权限，非终末地）权限，因为要挂载 ISO 和操作 WIM。

## 5. PE 引导注册：`pe boot`

```powershell
DesktopOps.Cli pe boot register   --wim <WIM> [--sdi <BOOT.SDI>] [--staging <目录>] [--description <文本>] [--allow-mutations] [--force]
DesktopOps.Cli pe boot status
DesktopOps.Cli pe boot unregister [--allow-mutations]
```

| 动作 | 说明 |
|---|---|
| `register` | 把 WIM/SDI 暂存到**系统盘**（默认 `C:\DesktopOpsPE`），写入部署计划与一次性引导序列（`bootsequence`、加载器条目、`{ramdiskoptions}`），全部写完后逐项 verify。默认 dry-run 只落计划；`--allow-mutations` 才写 BCD；`--force` 覆盖已有注册 |
| `status` | 显示暂存目录和文件、加载器 GUID、待执行 bootsequence、`{ramdiskoptions}`、钩子结果 |
| `unregister` | 清理一次性引导与暂存；默认 dry-run，`--allow-mutations` 才真正清理 |
| 关机方式 | 注册后要**优雅关机**（`shutdown /s /t 0` 或 `vmrun stop soft`），别硬重置，否则可能丢 BCD 事务日志 |
| 不会自动重启 | 注册和构建都不会替你重启电脑 |

**回滚**：`pe boot unregister --allow-mutations` → `pe boot status` 确认“待执行 bootsequence：无、加载器条目：无”。

## 6. 主机端准备计划：`pe-guided prepare`

进入 PE 前，先在正常 Windows 里把计划写进暂存目录：

```powershell
DesktopOps.Cli pe-guided prepare --staging D:\DesktopOpsPE `
  --disk 0 --windows-partition 3 --esp-partition 1 --capacity-gb 63 --index 1 `
  --mode manual --templates-root templates\diskpart
```

它会：校验计划、复制 diskpart 模板、把 `deploy-plan.json` 写进暂存目录。

| 模式 | 确认方式 | 行为 |
|---|---|---|
| `manual` | PE 里人工键入主确认串，再粘贴主机端 CNG 签发的 `BCDSIG-v1...` 信封（先用 `deploy bcd-authorize --plan <计划>` 签发，≤10 分钟有效；最多 3 次） | 实跑部署链；重启由用户按键确认 |
| `auto` | 确认串由准备端固化在计划里；BCD 签名信封由准备端用独立自动模式机器密钥 `DesktopOps-BcdApproval-Auto-v1` 静默签发（`UIPolicy=null`，无 CNG 弹窗、无需密码，非交互会话也可用），或显式传入 `--bcd-token <BCDSIG-v1...>`；信任锚为 `security\bcd-trust-auto-v1.pub`（该锚的 TTL 上限 45 分钟，覆盖「一次性重启 + PE 载入 ramdisk」这段无人可干预的时间）；PE 侧还要命令行 `--auto` 双保险 | 实跑部署链；仅 `rebootOnSuccess=true`（`--reboot-on-success`）才自动重启 |
| `probe` | 无需确认串/信封 | 只演练渲染，零变更、不重启 |

其它常用参数：

| 参数 | 作用 |
|---|---|
| `--discriminator <文本>` | 主确认串里的卷标/SN 判别串；不填则取分区卷标清洗结果，空则 `WINDOWS` |
| `--media-root <目录>` | ISO 挂载根；或 `--share-unc <unc> --share-letter <x:>` 走共享介质 |
| `--windows-letter` / `--esp-letter` / `--windows-label` | 盘符与卷标，默认 `W:` / `S:` / `WINDOWS` |
| `--driver-dirs a;b` / `--driver-packages a;b` | 离线驱动目录与补丁包（`.msu`/`.cab`） |
| `--first-boot-evidence` / `--first-boot-evidence-share <unc>` | 注册首登 SYSTEM 任务回收证据与清理报告（执行后自删）；可选额外复制到共享 |
| `--bcd-token <BCDSIG-v1...>` | 仅接受签名授权信封（旧口令 `BCD-OVERWRITE-OK` 已废弃）；auto 模式未给时直接静默用自动机器密钥签发（无 CNG 弹窗、交互/非交互均可）；显式提供时按自动信任公钥验签；manual 模式不固化信封 |
| `--v2` | 生成 v2 闭环计划（`desktopops.deployment-plan`）：自动算 `planSha256`、写暂存期望文件清单；`--mode auto` 时写入一次性授权 `Authorization` 与 `bcdApproval`，PE 侧缺授权/信封即拒绝 |

> 新版本计划建议用 `--v2`：它把计划内容和授权绑在一起，PE 侧改一个字节都能发现。

## 7. PE 里发生了什么：`pe-guided`

PE 里的 `pe-guided`（无子命令）会：

1. 定位 `deploy-plan.json`（默认在暂存根如 `C:\DesktopOpsPE`，或 `--plan`/`--staging` 指定）；
2. 环境守门：不是 WinPE 退出（NotPe）；没提权退出（Guard）；计划结构非法、确认串不匹配、`auto` 缺 `--auto`、旧口令/篡改/过期信封、信任公钥缺失或路径含重解析点一律 fail-closed（Guard，退出码 2）；在 D08 格式化之前完成 BCD 签名信封验签；
3. 确认串 + 签名信封守门通过后，复用部署执行链：环境/提权守门 → 盘符 → 复测 → 格式化 → `Apply-Image` → 离线驱动/补丁 → **D09d 一次性消费账本** → 清除旧 ESP BCD → `bcdboot` → NetFx3 → `unattend.xml`；D09d 写账本失败或跨作业/跨计划重放会立即阻断，不碰 BCD；
4. 结果写进 `deploy-result.json`（kind=`desktopops.pe-guided-result`），回写 RAM 卷、暂存目录、目标盘与 ESP；
5. 重启询问：`manual` 由用户按键确认，`auto` 仅 `rebootOnSuccess=true` 自动重启（10 秒），`probe` 永不重启。

部署链里三个容易踩坑、已经修掉的点（改清单/改代码时别弄丢）：

| 步骤 | 做了什么 | 为什么 |
|---|---|---|
| D02 | 计划没配共享（本地介质）时跳过 `net use` | 否则 PE 非交互环境下 `net use` 会等凭据输入挂住 |
| D08a | 格式化前若镜像位于将被格式化的目标分区，先把整个介质目录复制到非目标固定分区（要求剩余空间 > 镜像 + 1 GB） | 否则格式化时把 `install.wim` 一起删了 |
| D09d | 在 D09e 清旧 BCD / D10 `bcdboot` 之前把 BCD 授权信封写入一次性消费账本（UEFI：`S:\EFI\DesktopOps\bcd-approval-consumed.json`；Legacy：`W:\DesktopOps\bcd-approval-consumed.json`） | 同 job+plan 幂等、跨 job/plan 重放拒绝；写失败立即阻断，避免改完引导才发现授权无效 |
| D09e | UEFI 下 `bcdboot` 前删除 ESP 旧 `BCD` 及 `.LOG/.LOG1/.LOG2` | 否则旧 BCD 指向已格式化系统，部署后报 `0xc000000f` |

### 7.1 控制台进度条（pacman / ILoveCandy 风格）

交互式控制台（输出未重定向）下，`pe-guided` 会用单行原位刷新展示部署进度，约 200 ms 刷新一次，不设背景、不清屏、不改字体：

```text
(3/8) [####--------]  25%  正在应用 install 映像 (D09.apply-image)
```

- **阶段拆分**：固定 8 个阶段——校验/准备（环境、提权、确认串、固件、网络、共享、盘符）、复测与格式化（布局复测、复制/格式化）、应用映像（DISM `Apply-Image`）、驱动注入、离线补丁、引导（清理 ESP 旧 BCD + `bcdboot`）、NetFx3、`unattend.xml`。步骤号到阶段的映射在 `PeGuidedStepCatalog`。
- **百分比**：DISM 应用映像按其百分比实时推进；其余阶段按步骤完成度估算推进并单调递增。只有整次部署成功（`succeeded=true` 且未阻断）才会输出 `100%` 与完成结论；失败或阻断时进度停留在当前值，绝不显示 `100%`。
- **颜色**：使用 Kitty 默认 16 色调色板；`TerminalCapabilities.DetectColorSupport` 自动判定 TrueColor / 256 / 16 / 纯文本。可用环境变量覆盖：`NO_COLOR=1` 关闭颜色；`DESKTOPOPS_COLOR=truecolor|24bit|256|16|none` 强制级别；未指定时依次读 `COLORTERM`、`TERM`、`WT_SESSION`，Windows 控制台默认真彩色。
- **重定向/日志模式**：`Console.IsOutputRedirected` 为真时（管道、`> log.txt`、计划任务）不启用原地刷新与颜色，只逐行输出干净的阶段完成行与最终结论，不含 `\r` 覆盖残影，适合钩子与日志采集。
- **进度心跳与钩子结果**：真实执行期间会在暂存目录与 `X:\DesktopOps\progress.json` 写心跳（当前步骤、百分比、状态 running/succeeded/failed）；`hook-result.log` 追加 `guided mode=... blocked=... exit=... result=ok|fail`；最终结果仍写 `deploy-result.json`。

> 修改进度显示时保持这两条不变量：① 失败/阻断冻结且不出现 `100%`；② 重定向输出只包含干净整行。对应单测在 `tests/DesktopOps.Infrastructure.Tests/Pe/Guided/PeGuidedProgressTests.cs`。

## 8. 合规与分发（再念一遍）

1. FirPE ISO、Windows 镜像都要用户自己合法获取；本仓库和 Release 不内置、不下载。
2. 只适配了 FirPE 公开的钩子机制，与 FirPE 项目无官方关联。
3. 用 FirPE 做出的定制产物（含 FirPE 组件的 WIM）**不要**跟着本仓库或 Release 分发；要分发请自行遵守 FirPE 的授权条款（旧文档写作 LPL 2.0，**全称与现行条款请以 FirPE 仓库 LICENSE 为准，此处待核实**）以及其中第三方组件各自的许可。
4. `onBootFinished.cmd` 是本仓库自写的纯 ASCII 脚本，按本仓库 MPL 2.0 提供。

相关命令参数详见 [cli-reference.md](cli-reference.md)；失败排查见 [failure-recovery.md](failure-recovery.md)。
