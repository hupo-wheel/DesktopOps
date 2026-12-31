# 清单 Schema（manifests/ 字段说明）

> 本文所有“管理员”均指 **Windows 系统管理员权限（Administrator）**，**不是终末地的那位管理员**；下文简写为“管理员（非终末地）”。

DesktopOps 的原则是：**策略、软件、驱动、OEM 全部由清单驱动，不写死在代码里**。清单就在仓库根的 `manifests/` 目录下，以 YAML 为主，另有少量 JSON 数据文件。改清单 = 改行为；改代码 = 改能力。

## 0. 目录总览（按仓库现状）

```text
manifests/
  dns-presets.json          静态网络 DNS 预设（JSON）
  p4b/                      重装后在线配置（安全基线/隐私/电源/更新/布局/区域/时间/软件/驱动/OEM…）
    assets/                 defaultapps10.xml、layout10.xml、start11.json
  p4c/                      破坏性部署（方案 R 参数、部署驱动注入、部署后可选功能）
  pe/                       定制 PE 的源约束与钩子载荷
    assets/onBootFinished.cmd
    firpe.yaml
  optimize/                 Dism++ 等来源的系统优化目录（含 gpo/ 等价表、overrides/ 覆盖与冲突规则）
  cleanup/                  垃圾清理目录（Dism++ 空间回收、常用垃圾清理、DesktopOps 自研 Python 清理项，kind: cleanup.catalog）
    scripts/                清理 Python 脚本（cleanup_ops.py，由内置 Python 运行时执行）
  tools/                    重装后「小工具」目录（kind: tool.catalog；含预留的 scripts/）
  software/catalog.yaml     界面「软件安装」的分阶段软件目录
  drivers/                  驱动备份排除、WU 驱动过滤、存储控制器、虚拟化等规则
  debloat/                  AppX 去留名单、首登优化与 Defender 策略
  immunity/                  “流氓软件静默安装免疫”占位路径（rogue-immunity，本项目独立整理）
  oem/                       OEM 品牌信息注入、版本密钥、系统构建商信息
  registry/                  离线注册表注入（JSON）
  ed2k/servers.yaml          ED2K 服务器清单
```

> 说明：README 旧版里写的“p5”在当前 `manifests/` 下**没有对应目录**；P5 阶段（PE 引导部署）的参数以 `p4c/` 与 `pe/` 为准。如果你在别的分支看到 `p5/`，以那里的实际目录为准。

## 1. 所有清单的通用头

每份 YAML 开头基本长这样：

```yaml
schemaVersion: 1            # 清单格式版本，目前统一为 1
kind: p4b.power             # 清单类型，决定谁读它、怎么校验
metadata:
  id: power                 # 唯一 id
  displayName: 电源与休眠    # 界面/报告显示名
  description: ...          # 一句话说明
  requiresApproval: false   # 是否红线：真实执行须逐条 --approve
  rebootMayBeRequired: false# 改完是否可能要重启
```

记住两个关键开关：

- `requiresApproval: true`：属于“红线”，`--allow-mutations` 之后还要 `--approve <步骤ID>` 才会真执行，否则整步 Skipped。
- `rebootMayBeRequired: true`：报告里会标出来，提醒你可能需要重启生效。

## 2. `manifests/p4b/` —— 重装后在线配置

由 `remote configure --profile baseline|full|rollback` 消费；`profiles.yaml` 决定每个 profile 跑哪些步骤。

| 文件 | kind | 关键字段 | 做什么 |
|---|---|---|---|
| `profiles.yaml` | `p4b.profiles` | `profiles[].id / displayName / description / steps[]` | 定义 baseline（18 步）、full（追加红线项）、rollback（9 步 RB-*） |
| `security-baseline.yaml` | `p4b.security-baseline` | `systemAccess.*`（`minimumPasswordLength`、`passwordComplexity`、`maximumPasswordAge`、`lockoutBadCount`、`lockoutDuration`、`resetLockoutCount`）、`audit.*`、`registryValues[]`、`privilegeRights[]`、`services[]` | 生成 secedit 安全模板（INF），人工审阅后由 B11 应用；不内置 LGPO。**注意**：改了密码长度/锁定策略会立刻影响目标机账户策略 |
| `power.yaml` | `p4b.power` | `scheme`、`hibernate`、`timeouts[].setting/seconds` | 电源方案、休眠开关、AC 超时，全部经 `powercfg` |
| `privacy.yaml` | `p4b.privacy` | `registryValues[].id/hive/key/name/type/value/risk/description` | 遥测与隐私策略（如 `AllowTelemetry`、`DisableTailoredExperiencesWithDiagnosticData`） |
| `windows-update.yaml` | `p4b.windows-update` | `policies[].id/hive/key/name/type/value/risk`、`services[].id/name/startup/risk`、`scanInstall.mode/approved/maxMinutes` | WU 策略与服务启动类型；扫描安装默认关闭、需批准 |
| `shell-layout.yaml` | `p4b.shell-layout` | `startLayout.win10Xml/win11Json/applyToNewProfiles/users`、`taskbarLayout.win10Xml` | Win10 用 LayoutModification.xml；Win11 用 StartPins JSON，任务栏不支持 |
| `default-apps.yaml` | `p4b.default-apps` | `xmlFile`、`scope` | 用 DISM 官方导入默认应用关联（只影响新用户/未显式设置的用户） |
| `region.yaml` | `p4b.region` | `systemLocale`、`uiLanguageOverride`、`homeLocation`、`userLanguages[]` | 区域与语言；用户语言列表只对执行用户生效 |
| `time.yaml` | `p4b.time` | `timezone` | `tzutil` 设时区 |
| `w32time.yaml` | `p4b.w32time` | `serviceStartup`、`ntp.enabled`、`ntp.peers[]` | 时间同步；peers 为空时用域层次 |
| `features.yaml` | `p4b.features` | `features[].name/state/approved` | DISM 启停可选功能；每项都 `approved: false` 时整步 Skip |
| `software.yaml` | `p4b.software` | `packages[].id/enabled/displayName/source{type,path}/sha256/installer{kind,silentArgs,successExitCodes,timeoutMinutes}/verify/install/uninstall/dependsOn/approved/continueOnError` | 离线包优先、SHA256 必填、静默参数与验证探针来自清单；示例包默认停用（`enabled: false`） |
| `drivers.yaml` | `p4b.drivers` | `online[]{id,enabled,infPath,sha256,match.hardwareId,approved}`、`offline{imagePath,drivers[]}` | 在线 pnputil / 离线 DISM 两条路径；签名状态入报告；示例项默认停用 |
| `oem.yaml` | `p4b.oem` | `detection.vendorPatterns[]/uninstallRoots[]`、`uninstall.allowlist[]{displayName,match,silentArgs,verifyGone,approved}`、`protected[]` | 只识别 + 白名单编排 + 校验；不内置厂商版权内容；卸载默认 dry-run |

## 3. `manifests/p4c/` 与 `manifests/pe/` —— 部署与 PE

| 文件 | kind | 关键字段 | 做什么 |
|---|---|---|---|
| `p4c/deploy.yaml` | `p4c.deploy` | `mode.default/allowed`、`partitioning.{espMinimumSizeMb,msrSizeMb,windowsMinimumSizeGb,recoveryMinimumSizeMb,recoveryMinimumFreeMb}`、`image.{wimRelativePath,esdRelativePath,sxsRelativePath,allowEsdConvert}`、`cache.{directoryName,spaceMarginPercent}`、`confirm.{bcdApprovalMode,rTokenFormat,rTokenExpected}`、`stage.*` | 方案 R 的阈值与默认参数；`stage` 段是 `deploy --stage deploy` 缺省取值来源。当前阈值：ESP ≥ 300 MB、MSR = 16 MB、Windows 分区 ≥ 20 GB、恢复分区 ≥ 990 MB 且可用 ≥ 250 MB、缓存留 10% 余量、`allowEsdConvert: false`；`confirm.bcdApprovalMode` 当前固定为 `signedEnvelopeV1`（只接受 CNG 签名的 `BCDSIG-v1` 授权信封） |
| `p4c/drivers.yaml` | `p4c.drivers` | `directories[]{id,enabled,path,note}`、`packages[]{id,enabled,path,note}` | 用户自备离线驱动目录与补丁包；默认全部禁用；工具不内置、不下载任何厂商驱动 |
| `p4c/features.yaml` | `p4c.features` | `features[]{name,source,blockOnMissing,allowOnline}` | 仅 NetFx3；扫到 `sources\sxs` 才离线启用，缺源跳过并进人工待办；`allowOnline: false` 禁止联网下载 |
| `pe/firpe.yaml` | `pe.source` | `adaptedVersions`（当前 2.1.1）、`source.volumeLabelPattern`（`(?i)^FIRPE`）、`source.requiredFiles[]`、`source.wim.{path,minBytes,index}`、`source.extract[]`、`injection.hookStage`（`onBootFinished`） | 用“结构指纹”（卷标 + 必备文件 + WIM 体积下限）识别 FirPE；适配新版 FirPE 时优先改这里而不是改代码 |
| `pe/assets/onBootFinished.cmd` | 脚本 | — | 注入 PE 的钩子；在 `onBootFinished` 阶段调用 `DesktopOps.Cli.exe pe-guided --auto` |

#### `confirm` 段人话版（BCD 覆盖授权）

**这是什么 / 为什么要这样**：以前这里写的是固定口令 `bcdOverwriteToken: BCD-OVERWRITE-OK`，容易被脚本自动确认；现在改成模式开关 `bcdApprovalMode: signedEnvelopeV1`，真正能不能覆盖 BCD 由 CNG 签名的 `BCDSIG-v1` 信封说了算（为什么/威胁边界见 [security.md](security.md) 2.2）。

**正常写法**：

```yaml
confirm:
  bcdApprovalMode: signedEnvelopeV1
  rTokenFormat: DEPLOY-R-<disk>-<partition>-<labelOrSnLast4>-<capacityGB>
  rTokenExpected: DEPLOY-R-0-3-WINDOWS-63
```

**出错了会怎样**：`P4CManifestLoader` 是严格校验（fail-closed）——仍保留旧字段 `confirm.bcdOverwriteToken` 会直接报错“已废弃（旧静态口令不再接受）：请改用 confirm.bcdApprovalMode: signedEnvelopeV1”；`bcdApprovalMode` 不是 `signedEnvelopeV1` 也会加载失败；`stage` 段缺失、`rTokenExpected` 与四要素推导不一致同样拒绝加载。

**怎么自己检查**：`DesktopOps.Cli deploy --plan ...`（或任何加载 `manifests/p4c` 的命令）能正常读到 `signedEnvelopeV1` 即可；单元测试 `P4CManifestLoaderTests`、`DeployStageExecutorTests` 覆盖这两类迁移/校验错误。

## 4. `manifests/optimize/` —— 系统优化目录

所有 `*.yaml` 优化清单共用同一种骨架：`kind: 'optimize.catalog'`，包含 `metadata`（含 `attribution` 参考来源与授权说明）、`groups[].id/name`、`groups[].items[]`。

一个 item 的常见字段：

```yaml
- id: 'we-1-01'
  name: '关闭系统还原'
  kind: 'checkbox'            # 或 'combo' 等
  note: '恢复：删除 ... 并重启。'  # 给人看的恢复方法
  warning: '禁用后不再创建还原点...'  # 可选风险提示
  condition: { kind: 'os', op: '>=', version: '10.0' }   # 可选：适用条件
  operations:                 # 实际动作：regWrite / 服务 / 允许的命令等
    - kind: 'regWrite'
      hive: 'HKLM'
      key: '...'
      name: 'DisableSR'
      type: 'REG_DWORD'
      data: '1'
```

| 文件 | 来源 | 说明 |
|---|---|---|
| `dismpp-catalog.yaml` | Dism++ 10.1.1002.1B SystemOptimization（MIT） | 由 `optimize import-dismpp` 生成，**不要手改** |
| `xiaoyuer-catalog.yaml` | 设置方向参考同类工具（小鱼儿yr系统封装优化设置辅助工具；条目由本项目独立整理） | 系统体验优化：隐私与更新、资源管理器、网络、性能与自带软件等 |
| `win11-easy-catalog.yaml` | 设置方向参考同类工具（Windows11轻松设置 V1.14，作者：快乐无极；条目由本项目独立整理） | 系统设置优化：只收录注册表/服务/允许清单内命令，不收录软件安装、清理、HOSTS 编辑等交互工具 |
| `gpo/gpo-equivalents.yaml` | — | 组策略等价项对照 |
| `overrides/*.yaml` | — | `applicability`（适用性）、`conflicts`（冲突）、`defaults`（默认值）、`item-overrides`（单项覆盖）、`merges`（合并）、`taxonomy`（分类） |

校验与审计：`DesktopOps.Cli optimize check --catalog <文件>`、`optimize audit [--root manifests/optimize]`。

## 5. 其他目录

### 5.1 `software/catalog.yaml`（kind: `desktopops.software-catalog`）

- `routePolicy`：探测超时 `probeTimeoutMilliseconds: 2500`、探测字节 `probeBytes: 65536`、延迟/吞吐权重、缓存 `cacheMinutes: 30`、GitHub 镜像前缀列表（`direct`、`ghproxy`、`ghfast`、`ghproxy-net`）。
- `phases[]`：P0 运行库 / P1 影音与创作 / P2 办公与 AI / P3 日常桌面应用 / P4 游戏与娱乐 / P5 网络实验（eNSP）/ P6 开发工具（`phase` 取值 0–6；开发工具 `isDeveloperTool: true` 必须 `phase == 6` 且默认不勾选）。
- 分类标准（唯一维度：按用途/使用场景）：每个条目只属于一个阶段（一级分类，`category` 与阶段名称去掉 `P<n> ` 前缀后一致）和一个分组（二级分类 `group`）；不再按开源/商业、可选/必选、前置/本体等属性分桶，也不设单条目独立阶段。`order` 只在阶段内决定展示/安装顺序且同阶段不重复；执行顺序由计划器按“阶段 + order + **依赖先行拓扑排序**”生成——分类只看用途，依赖可跨分类声明（如 `ww-climanager` 属 P4 游戏与娱乐但依赖 P6 的 `python` / `uv`），计划器自动把被依赖项排到前面并生成“依赖延后”告警，清单校验不再禁止依赖位于更晚分类。阶段与分组总览（共 91 项）：P0 运行库（20 项：系统运行库，全部默认勾选；**20 项全部采用 `direct` 官方固定版本链接 + 实算钉死的 `sha256`，完全不依赖客户机 `winget.exe`**。其中 `openal-runtime` 用 `install.kind: zip` + `entryFile: oalinst.exe`（包内相对 `.exe` 静默运行）从官方 zip 安装；`physx-runtime` 用 `download.headers`（`Referer: https://www.nvidia.com/`）满足官方 CDN 防盗链，`direct` 下载的测速与下载请求均会携带该头；VC++ 2005 用无内层引号的 `/Q "/C:msiexec /i vcredist.msi /quiet /norestart"` 兼容 `ArgumentList` 传参）；P1 影音与创作（9 项：音乐播放、视频剪辑、录屏与直播、播放与解码、视频平台客户端）；P2 办公与 AI（9 项：办公软件、AI 助手、AI 编程）；P3 日常桌面应用（13 项：社交通讯、输入法、浏览器、手机互联、系统工具、远程控制）；P4 游戏与娱乐（17 项：游戏加速器、游戏平台、二游软件启动器、二游工具、桌宠软件）；P5 网络实验（eNSP）（8 项：eNSP 前置依赖、eNSP 本体）；P6 开发工具（15 项：开发工具、安卓开发、远程连接、包管理器，全部默认不勾选）。P3 `远程控制` 分组含 `teamviewer-official`（`direct` 官方 302 直链 + `exe` `/S` 系统级静默安装）、`sunlogin-official`（`api` 贝锐官方 webapi 解析 `downloadurl` + `manualDownload`）、`uu-remote-official`（`direct` 官方 `nie.163.com` 跳转入口实时取 302 签名直链 + `manualDownload`，官方默认用户级安装），三者默认不勾选、不设 `selectionGroup`（不互斥可共存，区别于 P6 SSH 类 `远程连接`）。互斥候选箱用 `selectionGroup` 表达、不另设分类：`music-player`（听歌二选一）、`video-editor`（必剪 / 剪映专业版二选一）、`input-method`（微信输入法 / 千问输入法 / 豆包输入法三选一，勾选其一自动取消另两项，同组同时选中多项的计划直接判无效）。
- `items[]` 常见字段：`id`、`name`、`publisher`、`version`、`category`、`group`、`description`、`phase`、`order`、`defaultSelected`、`selectionGroup`、`requiresAdmin`（这里指 **Windows 管理员权限，不是终末地那位**）、`dependsOn`、`autoSelectWith`、`note`、`detect{displayNamePatterns, publisherPatterns, appxName, filePaths}`、`download{type, url, urls, method?, body?, headers?, extractRegex?, repo, assetRegex, packageId, fileName, sha256?, command, args}`、`install{kind, args, arguments, successExitCodes, timeoutMinutes}`、可选 `uninstall{kind, packageName}`，以及互斥/手动下载等标记。
- `download.type: api`（官方入口动态解析，通用清单能力，不写死站点逻辑）：`url` 为官方入口地址，仅允许 `{timestamp}`、`{timestamp_ms}`、`{nonce}`、`{md5(...)}` 四种模板占位符（展开后须为不含 userinfo 的 HTTPS 绝对地址；`{timestamp}` = Unix 秒；`{timestamp_ms}` = Unix 毫秒；`{nonce}` = 每次解析随机生成的 16 位小写 hex；`{md5(inner)}` = 对递归展开后的 inner 求 UTF-8 小写 hex MD5，可嵌套、深度上限 8，其它写法或未闭合模板加载即拒绝）；`method` 可选 GET / POST（默认 GET）；`body` 仅 POST 允许（≤ 4096 字符，默认 `Content-Type: application/json`，`headers` 显式指定 `Content-Type` 时改用之）；`headers` 最多 10 项，名称须匹配 `^[A-Za-z0-9-]+$`，值不得含 CR/LF，禁止 `Host` / `Content-Length`，值支持与 `url` 同款模板占位符（同一次请求与 `url` 共用同一组 `timestamp` / `timestamp_ms` / `nonce`，值中出现 `{` `}` 时必须为合法占位符，非法模板加载即拒绝）；`extractRegex` 必填（`IgnoreCase` 可编译且至少含 1 个捕获组），从响应文本取第 1 个捕获组做 HTML 解码、去首尾空白、`\/`→`/`，仅接受 HTTPS 绝对地址（无 userinfo）并按 URI 去重生成候选（`IsMirror: false`，id `official-<host>`，随后交现有选路器与逐候选 failover / 缓存复用）。入口请求 20 秒超时、响应体上限 4MB、非 2xx 直接失败；无匹配或仅非 HTTPS 地址时报“未能从官方下载入口解析到有效地址（host）”。每次解析都会重新展开模板并生成新 nonce；短时效签名场景（官方接口返回约 60 秒有效的 `auth_key` 直链）首轮全部候选失败后自动重新解析并重试一次（仅 `api` 有此行为）。日志只记录 `packageId`、入口 host 与解析出的 host（`software.download.apiResolved`），**不记录完整签名 URL/query**。当前清单使用 `api` 的条目：`netease-uu`、`qiyou-accelerator`（POST + body + Origin/Referer 头）、`dolphin-accelerator`、`gf2-official`（`{md5(nonce={nonce}&timestamp={timestamp})}` 签名）、`bcut`、`doubao`、`workbuddy`、`trae`、`trae-cn`、`qianwen-ime`、`doubao-ime`、`azurpromilia-official`（请求头 `timestamp: '{timestamp_ms}'` + `sign: '{md5({timestamp_ms}gameId=35)}'` 签名）、`sunlogin-official`（向日葵官方 webapi 取 `downloadurl`）。
- `install.timeoutMinutes`：**严格 1–240**（整数，不填走默认；不留 1440 这类宽松口子）。清单加载时会**先遍历全部条目聚合所有非法项**，一次性报出而不是装到一半才失败，例如：

  ```text
  items.install.timeoutMinutes 必须在 1-240：foo: 0；bar: 241。请修改清单后重试。
  ```

  **出错了会怎样**：清单加载直接抛 `SoftwareCatalogException`（fail-closed）；界面「软件安装」/「首登软件」会把目录标为不可用（显示该错误），并禁用/拦截刷新、安装、更新、下载、生成计划、卸载等操作（不会只装了一半才报错）；`PeDeployService` 也已有不可用拦截。**怎么检查**：改完清单跑软件目录单测或直接打开软件安装页看是否仍提示目录不可用。
- `detect` 可选：用于把清单条目匹配到本机已安装条目：注册表 Uninstall 项（`displayNamePatterns` / `publisherPatterns` 正则）或 Appx/MSIX 包（`appxName` 及 displayName 正则）；缺省按条目名称启发式匹配。已安装来源同时包含 HKLM/HKLM WOW6432Node/HKCU 与 Appx，非 winget 安装的运行库、系统组件条目（`SystemComponent=1`）也能识别。软件页据此显示“已安装 + 本机版本”，并与最新版本比较显示“可更新至 x.y.z”；最新版本按 GitHub Release、winget show 或直链解析，探测对 GitHub 直连与镜像并发竞速并做 20 分钟内存缓存。
- `detect.filePaths[]`：CLI 工具（如 Scoop）无注册表卸载项时的检测方式：支持 `%USERPROFILE%` 等环境变量，任一文件/目录存在即判已安装（版本未知，不提供“一键更新”）；路径不得含 `..`。
- `routePolicy.mirrors[].hosts[]`（可选）：仅对匹配主机的源站地址拼接镜像前缀（如 `github.com`、`objects.githubusercontent.com`）；未声明时保持“前缀 + 任意地址”的原行为。
- `routePolicy.sourceMirrorGroups[]`（软件源镜像组，rate-mirrors 思路）：`id`、`kind`（`gitRepo` 为 Scoop git 源、`pypiIndex` 为 pip 索引）、`candidates[]{id, url, probeUrl?, zipUrl?, official}`；每组恰有一个 `official: true` 兜底候选、至少一个非官方镜像，URL 须 HTTPS。探测地址优先级 `probeUrl > zipUrl > url`（pip 组用 `/simple/uv/` 实测索引可用性，Scoop 组用 zip 产物探测），安装与配源时复用下载选路器（首包延迟 0.6 / 吞吐 0.4 加权，缓存 `cacheMinutes`）实测选优；**CN 优先**：只要存在健康的非官方镜像就选非官方并排在 official 之前，仅全部镜像探测失败才回退官方源并标注回退。`pip-index` 组内置清华/阿里/中科大/腾讯/华为/NJU/BFSU 等 PyPI 镜像 + 官方 PyPI 兜底。`install.kind: scoop` 需引用两个组（依次为 [Scoop 本体源, main bucket 源]）且 `download.type: direct`（官方 install.ps1）：先下载 install.ps1，再用内置引导脚本 dot-source 官方脚本并覆盖 `$SCOOP_PACKAGE_GIT_REPO` / `$SCOOP_PACKAGE_REPO` / `$SCOOP_MAIN_BUCKET_GIT_REPO` / `$SCOOP_MAIN_BUCKET_REPO` 后执行 `Install-Scoop`（已安装时幂等跳过）；`postInstall.sourceMirrors[]{group, configKey?, bucket?, pipConfigKey?}` 在装后按选优结果幂等写入：`configKey`/`bucket` 走 `scoop config` 与 `scoop bucket rm/add`，`pipConfigKey`（`section.option` 形式，如 `global.index-url`）走 `python -m pip config get/set <key> <url>`：兼容裸 URL、`key=value`、带引号值等 `pip config get` 输出；只有确认缺键（`No such key` 等）或现值不同才写入，读取出现其它异常时保留现值并告警；失败只告警不影响安装结果。探测会拒绝空响应以及非索引地址返回的 HTML 疑似错误页。装后配源结果会明确标注三种选路状态：`实测胜出`（实际探测成功并选优）、`未实测降级排序`（测速器不可用/跳过实测，只能按默认/历史排序降级）、`实测失败回退官方源`（全部镜像不健康或未配置可用镜像，回退官方兜底）；三种状态含义与排查见 [failure-recovery.md](failure-recovery.md) 第 9 节。bucket 缺失时直接 `bucket add`；已有 git bucket 先记录旧 remote，`rm` 失败即中止，`add` 失败会自动尝试恢复旧源并在结果中报告是否恢复成功，恢复失败时给出人工恢复命令；`Commands` 仅记录成功写入的命令。回滚：`scoop config SCOOP_REPO https://github.com/ScoopInstaller/Scoop`，`scoop bucket rm main` 后 `scoop bucket add main https://github.com/ScoopInstaller/Main.git`；pip 回滚：`python -m pip config unset global.index-url`。注：gitee scoop-installer 为社区镜像（本体是带代理修补的下游库、约 10 天同步，bucket 约 4 小时同步），bucket 内二进制安装包不走镜像（仍取 GitHub/官方 CDN）。
- 下载完整性（fail-closed）：`download.sha256` 为可选的 64 位十六进制 SHA-256；`githubRelease` 优先组合清单 `sha256` 与 GitHub API 资产 `digest`（两者都有时必须一致，都没有则拒绝下载），API 不可用回退 HTML 时必须配置清单 `sha256`；`direct` 配置 `sha256` 后缓存复用、候选下载与多线路切换均强制比对；`api` 解析出的候选与 `direct` 一样，配置 `sha256` 时缓存复用与候选下载强制比对，未配置则由官方 HTTPS 入口与响应解析兜底；`install.kind: scoop` 必须配置 `sha256`，并把官方 `install.ps1` 钉在固定 commit URL 上。
- 清单安全校验补充（fail-closed）：`sourceMirrorGroups[].kind` 仅允许 `gitRepo` / `pypiIndex`；`scoop` 必须引用 `gitRepo` 组，`pip` / `uvTool` 与 `pipConfigKey` 必须引用 `pypiIndex` 组，`configKey` / `bucket` 必须引用 `gitRepo` 组；`download.command` / `fallbackCommand` 仅允许 `python`、`uv`、`pwsh`、`powershell.exe`（禁止路径、空白、引号）；所有 HTTPS 地址（含镜像候选与下载模板）禁止携带 `userinfo`（用户名密码）；任一不满足整份清单拒绝加载。
- `install.kind: pip`：pip 包管理安装执行器（`download.type: command` + `command: python` + `args: [-m, pip, install, ...]`，`install.sourceMirrorGroups` 至少一个组）：先按镜像组测速选优并把胜者写入 `python -m pip config set global.index-url <url>`（幂等），再执行 pip 安装命令使其走最优 CN 源；无选路器时跳过配源并注明；检测到环境变量 `PIP_INDEX_URL` 非空时在消息中提示其优先于 pip 配置（`postInstall.sourceMirrors` 写 `pipConfigKey` 的路径同样检查并提示）。`python` 条目通过 `postInstall.sourceMirrors` 的 `pipConfigKey` 同样配置 pip 源；`uv` 条目为 `kind: pip` + `sourceMirrorGroups: [pip-index]`，安装/升级走 pip，自动卸载由下方 `uninstall` 规则接管。
- `install.kind: uvTool`：uv 工具安装专属执行器（`download.type: command` + `command: uv` + `args: [tool, install, <包名>]`，可选 `install.sourceMirrorGroups`）：按序定位 uv 可执行文件——Python 同级 `Scripts\uv.exe`（pip 安装，首选）→ 注册表 `PythonCore\*\InstallPath\Scripts\uv.exe` → `%USERPROFILE%\.local\bin\uv.exe`（旧版 zip）→ WinGet Links → 刷新后的 PATH 上的 `uv`；配置了 `sourceMirrorGroups` 时先测速选优并追传 `--default-index <url>`（uv 不读 pip.ini，`ww-climanager` 用 `pip-index` 走 CN 源）；执行 `uv tool install …` → 用 `uv tool list` 校验输出的首列包名是否与目标完全一致（不做子串匹配），未出现判失败 → 校验通过后把 `%USERPROFILE%\.local\bin`（uv tool shim 目录）幂等写入用户 PATH（HKCU），保证新终端能找到 `ww` 等工具；找不到 uv 时给出明确失败信息。`ww-climanager` 通过 `dependsOn` 显式依赖 `python` 与 `uv`。
- `postInstall.pwshCompletion{zshStyle?, tools?[]}`：安装后为 PowerShell 7（pwsh）配置补全——`zshStyle: true`（`clink`、`powershell-7` 触发）向 `%USERPROFILE%\Documents\PowerShell\Profile.ps1` 的受管区块（`# >>> DesktopOps shell completion >>>` … `# <<< DesktopOps shell completion <<<`）幂等写入 PSReadLine zsh 风格设置（Tab `MenuComplete`、上下键 `HistorySearchBackward/Forward`、PSReadLine ≥2.2 时 `-PredictionSource History -PredictionViewStyle ListView`），区块外用户内容保留；`tools: [uv|pip|ww]` 生成 `completions\<tool>.ps1`（uv: `uv generate-shell-completion powershell`；pip: `python -m pip completion --powershell`；ww: 先试 `ww --show-completion powershell`，在非交互父进程下 Typer 报 Shell not supported 时回退 `_WW_COMPLETE=source_powershell` 环境变量注入 + 无参执行，由 `ProcessRequest.Environment` 只对子进程生效），profile 启动时自动 dot-source 存在的脚本；pwsh 执行策略为 `Restricted` 时 profile 不会生效，仅提示 `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned` 不自动改策略；工具失败只降级告警。只作用于 pwsh 7 的 current-user profile，不修改 Windows PowerShell 5.1。`Profile.ps1` 采用临时文件原子替换并保留 `Profile.ps1.desktopops.bak` 备份；受管区块标记不是恰好一对时拒绝修改并降级告警。
- `install.kind: userBinZip`：便携 zip 解压安装（通用能力，当前清单未使用）：自动去掉单一顶层目录、防止路径越界；先在目标同目录暂存并备份同名文件，全部成功后再落位，失败自动回滚，目标为重解析点时拒绝覆盖；解压后写 `HKCU\Environment\Path` 并同步当前进程 PATH；`uv` 条目已改为 pip 包管理安装（`detect.filePaths` 指向 `%ProgramFiles%\Python315\Scripts\uv.exe`，并保留旧 `.local\bin` 与 WinGet Links 路径兼容）。`download.type: command` / `install.kind: command` / `pip` / `uvTool` 定位可执行文件时会按“注册表 PythonCore / `%ProgramFiles%\Python3*` → 当前进程 PATH → 注册表刷新后的机器/用户 PATH”解析绝对路径，并跳过 `Microsoft\WindowsApps` 下的商店 python 别名，解决同一次会话内刚装完 Python 后当前进程 PATH 过旧或命中应用商店空壳的问题。
- `install.kind: zip`：通用压缩包解压安装到 `software-tools\<id>\`：先解压到同父目录的临时暂存目录，校验完成后再原子替换旧目录；旧目录先移到备份，替换失败自动恢复，成功后再清理备份；目标目录为重解析点时拒绝覆盖，避免 zip-slip / junction 逃逸与半解压残留。
- `uninstall{kind, packageName}`（可选）：声明包管理器卸载规则，`kind` 仅允许 `pip` / `uvTool`，`packageName` 须匹配 `^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$`（禁止空白与前导 `-`，作为独立参数经 `IProcessRunner` 传入，不拼 shell）。加载时还会与安装命令交叉校验（fail-closed）：`pip` 要求 `install.kind: pip` 且有效参数（`download.args`，为空时回退 `install.arguments`）在 `install` 之后出现同名的非选项包名；`uvTool` 要求 `install.kind: uvTool`、`download.command` 为 `uv` 且参数形状为 `[tool, install, <packageName>]`；包名对不上或命令形状不符直接拒绝加载。当注册表/Appx 未匹配到本机条目（`match is null`）时，`pip` 执行 `python -m pip uninstall -y <包名>` 后用 `python -m pip show <包名>` 复核（查不到即判已卸载）；`uvTool` 执行 `uv tool uninstall <包名>` 后用 `uv tool list` 的首列包名精确比对复核（避免把 `ww-manager-extra` 当成 `ww-manager`）。两条路径都会同时复查 `detect.filePaths` 是否仍有产物，避免把 WinGet 等其它渠道留下的同名工具误报为已卸干净。若存在注册表/Appx 匹配项，仍优先走系统卸载（兼容通过 WinGet 等其它渠道安装的同名工具）。当前 `uv` 声明 `{kind: pip, packageName: uv}`，`ww-climanager` 声明 `{kind: uvTool, packageName: ww-manager}`（其 `detect.filePaths` 指向 `%USERPROFILE%\.local\bin\ww.exe`）。**Scoop 本体**（`install.kind: scoop`）禁止声明 `uninstall`，且纯 `filePaths` 命中、无 `uninstall` 规则的条目不显示卡片卸载按钮；手动卸载 Scoop 普通包用 `scoop uninstall <包名>`，卸载 Scoop 本体用 `scoop uninstall scoop`（官方流程会警告连带移除全部 Scoop 应用并等待确认）。服务层对这类条目调用 `UninstallAsync` 时会返回明确的手动卸载提示且不执行任何进程，不再误报“未在本机检测到该软件”。
- `download.type × install.kind` 兼容白名单（fail-closed，未知组合加载即拒绝）：`githubRelease→exe/msi/msix/zip/userBinZip/powershellBundle/manualDownload/manualImport`；`api→exe/msi/msix/zip/userBinZip/powershellBundle/manualDownload/manualImport`（与 githubRelease 同集合，不含 scoop）；`direct→exe/msi/msix/zip/userBinZip/powershellBundle/manualDownload/manualImport/scoop`（不含 `command`：command 执行器只消费 `download.command`/`args`，不会消费直链下载文件）；`winget→winget`；`command→command/uvTool/pip`；`manual→manual/interactive`；`local→exe/msi/zip/manualDownload/manualImport`。`phase` 取值 0–6；开发工具（`isDeveloperTool: true`）必须 `phase == 6` 且默认不勾选；依赖可跨分类声明，计划器按依赖先行拓扑排序并把被依赖项提前，跨分类依赖会生成“依赖延后”告警。
- 流程：先自动下载（`download`），再由用户点卡片上的“安装”（`install`）；已安装且有新版本时可点“更新”，也可使用顶部“一键更新”（确认后逐个下载并安装，不会自动重启）；可自动卸载的已安装条目显示“卸载”按钮（支持 `SupportsCardUninstall`：有包管理器卸载规则或无 `filePaths` 的常规条目），卸载前二次确认，包管理器卸载弹窗展示具体命令并事后复核，其余走 Windows 程序和功能或 Appx 卸载通道。`type: manual` 的条目只给官方页面链接。

### 5.2 `drivers/`

| 文件 | kind | 作用 |
|---|---|---|
| `backup-exclusions.yaml` | `drivers.backup-exclusions` | 规则 `rules[].{id, providerContains, nameContains, hardwareIdContains}`：远程控制虚拟显示、虚拟网卡、虚拟机设备、过滤驱动不迁移 |
| `wu-driver-filters.yaml` | `drivers.wu-filters` | 规则 `rules[].{id, reason, driverClasses, vendorContains, hardwareIdContains, vendor, respectOptimizationSwitch, allowGlobalFallback}`：默认保留驱动更新，只屏蔽单独处理的 AMD/NVIDIA 显卡驱动 |
| `storage-controllers.yaml` | `drivers.storage-controllers` | 存储控制器识别（Intel VMD / AMD RAID）：`rules[].{id, kind, vendorToken, nameContains, serviceContains}` |
| `virtualization.yaml` | `drivers.virtualization` | 虚拟化环境识别：`patterns[].{platform, keywords}`，命中后跳过全部驱动相关步骤 |
| `optimization-conflicts.yaml` | `drivers.optimization-conflicts` | 优化冲突：`items[].{id, reason}` 列出会关闭 WU 驱动更新的优化项，驱动流程不得依赖 WU 驱动更新 |
| `vendor-sources.yaml` | `drivers.vendor-sources` | 官方更新源：`allowedHosts[]`、`providers[].{id, source(updateCatalog\|vendor), vendor, enabled, endpoint, downloadDialogEndpoint, browserUserAgent, sha256Overrides}`；当前启用 Microsoft Update Catalog，AMD/NVIDIA/Realtek 厂商源默认禁用；未在 `sha256Overrides` 钉住哈希的驱动包不下载并回退备份 |
| `audio-companion.yaml` | `drivers.audio-companion` | 声卡功能驱动与音效伴侣组件识别：`deviceClasses[]`、`devicePathContains[]`、`rules[].{id, category(function\|companion), infNameContains, providerContains, fileNames}`、`mixedOrUnknownDefault`；命中 companion 或归属不明的包延后首登安装 |
| `vendor-keep-whitelist.yaml` | `optimize.vendor-keep-whitelist` | AMD/NVIDIA 厂商管理软件与服务/注册表/路径/计划任务永久白名单，供优化精简与清理避让 |

### 5.3 `debloat/`

| 文件 | kind | 关键字段 / 说明 |
|---|---|---|
| `appx-selection.yaml` | `debloat.appx` | `protected[]`（保留名单，如商店、winget、Edge、照片、计算器、记事本、截图、画图、终端）、`packages[].{name, displayName, remove, group}`；框架包/资源包/依赖由引擎保护 |
| `optimizations.yaml` | `debloat.optimizations` | `defenderPolicy{enabled, mode: policy-disable, secHealthUi, tamperProtection{policies 等}, order}` + 注册表/服务/计划任务项；**不删文件**，只写策略并读回验证；重启后生效 |

### 5.4 `cleanup/`（垃圾清理清单，kind: `cleanup.catalog`）

由界面「系统清理」与 `cleanup scan/run` 消费；加载器 fail-closed：路径不安全、命令不在白名单、高风险未要求确认、未知操作类型都会使整份清单加载失败。

- 通用字段：`metadata.{id, displayName, description, attribution}`、`groups[].{id, name, items[]}`。
- 条目：`id`（跨清单唯一）、`name`、`description`、`riskLevel: low|medium|high`、`requiresConfirmation`、`defaultSelected`、`recovery`（恢复说明）、可选 `condition`（`os` / `file` / `and` / `or` / `not`）、`operations[]`。
- 约束：`high` 必须 `requiresConfirmation: true` 且 `defaultSelected: false`；当前清单约定 `low`/`medium` 默认勾选（`DefaultSelected == true`，由清单测试守卫）。`folderContents` 路径禁止通配符与 `..`，`%SystemRoot%`、磁盘根、用户目录等受保护路径与其祖先目录由路径守卫拒绝。
- 操作类型：
  - `folderContents`：`path`（支持 `%变量%`）、`include[]`（默认 `*`）、`exclude[]`、`recurse`（默认 `true`）、`minAgeHours`；删除目录内容并保留目录本身，跳过重解析点与占用文件。
  - `file`：`path`（仅末段可含通配符）、`exclude[]`、`minAgeHours`；删除匹配文件。
  - `recycleBin`：清空所有固定磁盘 `$Recycle.Bin` 内容，保留回收站与 SID 目录。
  - `command`：`fileName` 必须在白名单（`dism`、`wevtutil`、`vssadmin`，固定解析到 System32）、`args[]`、`okExitCodes[]`、`timeoutMinutes`（1..240），经 `IProcessRunner` 执行。
  - `shellNewOrphans`：`hive`（`HKLM` / `HKCU`）、`rootKey`（默认 `Software\Classes`）；仅删除缺少默认 ProgID 且无 `OpenWithProgids` 的扩展名键下的 `ShellNew` 子键。
  - `restorePointsKeepLatest`：通过 `vssadmin list shadows` 计数，用 `/oldest` 逐个删除系统盘较旧还原点，保留最新 1 个。
  - `thisPcNamespaceLinks`：删除 `Explorer\MyComputer\NameSpace`（HKLM 64/32 位与 HKCU）下非系统自带的 GUID 子键，清除百度网盘、123 云盘、WPS 云盘等注入“此电脑”的快捷方式，保留系统文件夹与磁盘。
  - `pythonScript`：`script`（相对 `manifests/cleanup/scripts` 的 `.py` 路径）、`args[]`、`timeoutMinutes`（1..240）；由内置 Python 运行时以 `python cleanup_ops.py <scan|execute> <args...>` 调用，脚本最后一行输出 JSON `{"ok":true,"bytes":123,"message":"..."}`；扫描与 dry-run 使用 `scan`，实际执行使用 `execute`，失败或未配置运行时均 fail-closed。当前 `cleanup_ops.py` 实现的操作：`wpsOldVersions`（按已安装 WPS 当前版本清理旧版目录）、`brokenDesktopShortcuts`（仅删除指向本地固定盘且目标不存在的桌面 `.lnk`/`.url`，跳过网络/UWP/`shell:`/解析失败项）、`screenshots`（系统“截图”已知文件夹顶层图片，覆盖 PrtScn 与 Win+Shift+S 产物）、`kernelDiagJunk`（DumpStack、WMI ETL、CrashDumps、LiveKernelReports 附属文件）、`prefetchCache`（`%SystemRoot%\Prefetch\*.pf`）、`staleDriverPackages`（`pnputil` 枚举驱动仓库与设备引用，仅候选未被当前设备引用的 `oem*.inf`，不加 `/force`）、`supersededAppx`（`Get-AppxPackage -AllUsers` 筛选同 family+arch 存在更高版本的旧包，排除框架/资源/不可移除后用 `Remove-AppxPackage -AllUsers` 移除）。脚本内的 `pnputil`/PowerShell 经 subprocess 调用并捕获退出码与输出（UTF-8/OEM 代码页回退解码），占用中文件与重解析点跳过。
- 现有清单：`dismpp-cleanup.yaml`（临时文件/缓存/日志/更新组件/系统还原点）、`xiaoyuer-cleanup.yaml`（常用垃圾清理：回收站与最近记录/右键新建残留/此电脑净化）、`desktopops-cleanup.yaml`（WPS 旧版残留、桌面失效快捷方式、截图目录、内核诊断残留、Prefetch、旧驱动包、被取代的 Appx 旧包，均通过 `scripts/cleanup_ops.py` 执行）。

### 5.5 `tools/`（小工具目录，kind: `tool.catalog`）

由界面「小工具」与 `tools list/run` 消费；已接入内置 Python 运行时（官方 embeddable 3.15.3，首次使用解压到 `C:\ProgramData\DesktopOps\python\3.15.3`，经 `IProcessRunner` 子进程隔离调用），该运行时同时供系统清理的 `pythonScript` 项使用。

- 通用字段：`metadata.{id, displayName, description}`、可选顶层 `routePolicy.githubMirrors[]`（复用软件下载的 GitHub 镜像策略）、`tools[]`。
- 通用条目：`id`（跨清单唯一）、`name`、`description`、`kind`（处理器类型，小写字母/数字/连字符，与 `IToolHandler.Kind` 对应）、`group`、`riskLevel: low|medium|high`、`requiresConfirmation`、`supportsDryRun`（缺省 `true` 且必须为 `true`）、`recovery`（恢复说明，必填）、`timeoutMinutes`（1..240，缺省 10）、`args[]`（可选参数）、`source`、`license`、`version`、`homepage`（HTTPS）、`actionLabel`（主按钮文案）、`conflictsWith[]`（互斥工具 id）。
- `kind: python`：`script` 必须是 `manifests/tools/scripts/` 下的相对 `.py` 路径（禁止 `..`、盘符与通配符）。
- `kind: link`：`url`（HTTPS）必填；仅打开官方页面，不下载不修改系统；`detect: oldnewexplorer` 时展示安装状态。
- `kind: download-install`：`downloadUrl`（HTTPS）、`sha256`（64 位十六进制）、`fileName`（安全的 `.exe/.msi` 文件名）、`detect`（`uxtheme-patched` / `mactype` / `oldnewexplorer`）必填；`installArgs[]` 为空表示交互安装向导。下载经 `ToolArtifactDownloader` 复用 `DownloadRouteSelector`（延迟 + 吞吐加权）与 `routePolicy.githubMirrors`，校验 SHA256 后经 `IProcessRunner` 运行安装程序，结束自动探测状态。
- `kind: font-changer`：基于 `Tatsu-syo/noMeiryoUI`（MIT）移植的字体修改；参数 `action=apply|restore`、`face`、`size`、`bold`；检测到 MacType 时禁止执行；`conflictsWith` 建议声明 `mactype`。
- `kind: profile-relocation`：由 `ProfileRelocationService` 执行家目录迁移，参数 `action`（`known-folders` 默认 / `full-profile` / `restore`）、`target`、`sid`、`removeSource`。`known-folders` 在线把桌面/文档/下载/图片/音乐/视频复制（robocopy）到目标目录并更新 `HKCU\...\User Shell Folders`；`full-profile` 仅在非当前用户（WinPE 或其他管理员账户）下执行，先 `reg export` ProfileList 键备份，再 robocopy 复制并更新 `ProfileImagePath`；`restore` 按备份还原注册表路径。所有注册表写入与复制经 `IProcessRunner`，执行前自动备份，计划生成（预演）只读。
- 约束：`high` 必须 `requiresConfirmation: true`；缺少处理器时执行明确失败、不做任何系统变更；所有处理器 dry-run 只返回计划不修改系统；状态探测实现 `IToolStatusHandler`（只读）。
- 示例条目见 `manifests/tools/catalog.yaml`（`profile-relocation`、`theme-unlock`、`mactype`、`oldnewexplorer`、`font-changer`、`theme-download`）；`kind: python` 与内置运行时接口已就绪，当前清单暂不声明 Python 工具。
- 接口：`IToolCatalogProvider`、`IToolService`、`IToolHandler`、`IToolStatusHandler`、`IUrlLauncher`（`src/DesktopOps.Core/Tools/`）；实现在 `src/DesktopOps.Infrastructure/Tools/`（`ToolService`、`PythonToolHandler`、`BundledPythonRuntime`、`ToolArtifactDownloader`、`LinkToolHandler`、`DownloadInstallToolHandler`、`FontChanger/`、`ProfileRelocation/`（`ProfileRelocationService`、`WindowsProfileRegistry`、`PhysicalProfileFileSystem`）、`ProfileRelocationToolHandler`、`IToolSystemProbe`）。

### 5.6 其余

| 文件 | 说明 |
|---|---|
| `immunity/rogue-immunity.yaml` | kind `immunity.catalog`；`metadata.{id, displayName, description, attribution}`、`entries[].{id, name, paths[]}`，在常见捆绑推广/静默安装软件的默认目录创建只读占位（`%变量%` 在首登时展开），阻断静默安装；共 83 项（含 360 全家桶及衍生品），本项目独立整理 |
| `oem/oem-brands.yaml` | kind `oem.brands`；`metadata.{id, displayName, description, attribution}`、`brands[].{id, match[], manufacturer, supportUrl}`，按本机 SMBIOS 厂商匹配后写 OEMInformation；位图由用户自备 `assets/oem/<品牌id>/logo.bmp`，不内置任何版权图片 |
| `oem/license-edition-keys.yaml` / `oem/oem-system-builders.yaml` | 版本密钥与系统构建商信息 |
| `registry/default.json` | `{ "version": 1, "items": [{ id, enabled, description, risk, hive, key, valueName, valueType, valueData }] }`；离线注册表注入，支持 `REG_SZ/DWORD/QWORD`，键路径禁止前导反斜杠与 `..`；示例项 `enabled: false` |
| `dns-presets.json` | `{ "version": 1, "presets": [{ id, displayName, description, mode, primary, secondary }] }`；6 项：`dhcp`、`aliyun`、`tencent`、`cnnic`、谷歌、自定义 |
| `ed2k/servers.yaml` | `servers[].{host, port, name}`，下载时并发探测延迟优先用最快的服务器 |

## 6. 新增一项的最小步骤

以“给隐私清单加一条注册表策略”为例：

1. 打开 `manifests/p4b/privacy.yaml`，在 `registryValues:` 下追加：

   ```yaml
   - id: disable-something-new        # 唯一
     hive: HKLM
     key: SOFTWARE\Policies\Microsoft\Windows\Something
     name: SomeValue
     type: REG_DWORD
     value: '1'
     risk: low                        # low / medium / high
     description: 一句话说明它做什么
   ```

2. 确认 `metadata.requiresApproval` 是否符合你的预期（`false` 则不需要 `--approve`）。
3. 先跑演练验证：`DesktopOps.Cli remote configure --target <主机> --profile baseline --dry-run --evidence <目录>`，看 `report.json` 里这一步的 `changes`。
4. 真实执行时按 [cli-reference.md](cli-reference.md) 的闸门规则来。

改完后别忘了：如果新增的是“会改系统且不可逆”的项，把 `requiresApproval` 设为 `true`，并在 `description` 里写清回滚方法。
