# 软件安装模块新改动 VM 实测报告（Win10 22H2 / Win11 26H2）

- 验证日期：2026-12-28
- 基线提交：`dev @ 4939f8b`（软件安装新增 Scoop 源测速选优与 uv 支持并修复审阅遗留问题）
- 验证主机：YuehaiClient02（VMware Workstation，WinRM 静态 IP `172.16.20.10`，DPAPI 凭据 `vmverify`=Administrator）
- 虚拟机（均从 `*-verified` 快照恢复后测试，测试后已回滚该快照并保持关机）：
  - `C:\mihoyo\vm\win10-22h2\`（Windows 10 专业版 19045，BIOS）
  - `C:\mihoyo\vm\win11-26h2\`（Windows 11 26H2 26300）
- 证据目录：`artifacts/software-vm-test/`（`publish/` 新发布包、`probe/` 探测程序源码、`scripts/` 夹具脚本、`evidence/{win10-22h2,win11-26h2}/`）

## 1. 总体结论

两台系统均通过全部检查项；实测中发现 **5 个产品缺陷/健壮性问题**，均已修复、补单测并从干净快照重测通过。

| 系统 | 清单加载 | Planner/P6 告警 | detect.filePaths | Scoop 安装+配源 | uv 安装 | ww-climanager 安装 + `ww` 回显 | 幂等重跑 | App 软件页 | 结果 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Win10 22H2 | 76 项通过 | 通过 | 装前 false/false → 装后 true/true | 通过（28.8s） | 通过（72.5s） | 通过（43.1s） | 通过 | 通过（76 项/已选 20/已检测 2 项已安装） | 通过 |
| Win11 26H2 | 76 项通过 | 通过 | 装前 false/false → 装后 true/true | 通过（58.3s） | 通过（198.4s） | 通过（33.7s） | 通过 | 通过（76 项/已选 20/已检测 3 项已安装） | 通过 |

## 2. 逐项结果

### 2.1 清单加载与 Planner（#4/#6）

- `ManifestSoftwareCatalogProvider` 加载 76 项成功（兼容矩阵校验通过，含 `scoop` `uv` `ww-climanager`）。
- `PlanAsync(["haiyu"])`：`plan.Valid=true`；自动加入 `ww-climanager、Python、uv`；步骤顺序 `haiyu(P3.5/exe) → python(P5/exe) → uv(P5/userBinZip) → ww-climanager(P6/uvTool)`；`Warnings` 含“P6 依赖收尾包含 1 项（ww-climanager 命令行版鸣潮管理器），将在 P5 开发大类安装完成后执行。”（通用告警，不点名 id）。
- `ExcludedIds:["ww-climanager"]` → 计划仅 `haiyu`。

### 2.2 Scoop（安装 + 源镜像选优 + 装后写源）

两台干净系统均无 git（官方 install.ps1 走 zip 分支）：

| 项 | Win10 22H2 | Win11 26H2 |
| --- | --- | --- |
| install.ps1 下载 | 经 `mirror-proxy-ghproxy-raw.githubusercontent.com` 成功（直连 raw 在测试时段偶发 SSL 失败，被镜像绕过） | 同左 |
| 选优结果（安装时） | 本体 gh-proxy、main bucket gh-proxy（zip 镜像安装） | 同左 |
| 落盘 | `%USERPROFILE%\scoop\shims\scoop.cmd` 存在；`buckets\main` 为 zip 解压（无 `.git`） | 同左 |
| 装后配源 | `scoop config SCOOP_REPO` 写入选优源 `https://gitee.com/scoop-installer/scoop`（`~/.config/scoop/config.json` 同步）；main bucket 报“为 zip 解压安装（无 .git），保留安装时镜像源” | 同左 |
| 幂等重跑 | 成功，跳过重装（“Scoop 已安装，跳过安装（幂等）”），`SCOOP_REPO 已是当前最优源`，配置不变 | 同左 |

> 说明：安装时与 postInstall 各自独立选优，时段不同命中镜像可能不同（均为健康镜像：gh-proxy / gitee-scoop-installer）。

### 2.3 uv（githubRelease + userBinZip）

- 下载：astral-sh/uv 最新 release 的 `uv-x86_64-pc-windows-msvc.zip` 经多源选路（gh-proxy 等）下载；解压 3 个文件到 `C:\Users\Administrator\.local\bin` 并写入用户 PATH。
- 验证：`uv 0.14.0 (5fa93ac02 2026-12-17 x86_64-pc-windows-msvc)`；`detect.filePaths`（`%USERPROFILE%\.local\bin\uv.exe`）装前 false → 装后 true。

### 2.4 ww-climanager（uvTool）与终端回显

- `InstallPackageAsync("ww-climanager")` 成功，消息：“安装完成。 已通过 uv tool list 验证：ww-manager。”
- `uv tool list`：`ww-manager v2.5.7` / `- ww`；`where ww` → `C:\Users\Administrator\.local\bin\ww.exe`。
- **终端回显**（以注册表 Machine+User PATH 启动全新进程）：
  - `cmd /c "ww & echo RC=%errorlevel%"` → 输出 `Usage: ww [OPTIONS] COMMAND [ARGS]...`（含版本 v2.5.7 与命令列表），`RC=0`，非“不是内部或外部命令”；
  - `powershell -NoProfile -Command "ww"` → 同样输出 Usage，非 CommandNotFoundException。
- 幂等重跑：成功，`uv tool list` 仍含 ww-manager，新终端 `ww` 回显正常。

### 2.5 App 集成

- 以新发布 `robocopy /MIR` 覆盖 `C:\Program Files\DesktopOps`（guest 内 `catalog.yaml` SHA256 与主机一致：win10 轮 `9fee1e9a…` / 最终轮 `842fe9ea…` 对应各轮构建），交互式计划任务启动 `DesktopOps.App.exe --route software`。
- 截图：`evidence/win10-22h2/app.png`、`evidence/win11-26h2/app.png`——软件安装页均正常加载（76 项/已选 20 项；检测到已安装项数 Win10=2、Win11=3），日志无清单加载错误。

## 3. 发现的问题与修复

| # | 现象（VM 实测） | 根因 | 修复 | 复测 |
| --- | --- | --- | --- | --- |
| 1 | Scoop 引导脚本执行即报 PowerShell 语法错误（`UnexpectedToken`，指向参数块 `)`） | `ExtractScoopBootstrapScript` 将内嵌 `install-scoop.ps1` 以无 BOM UTF-8 写入临时目录，Windows PowerShell 5.1 按 ANSI 解析中文注释导致引号错位 | 写入时统一前置 UTF-8 BOM（已有 BOM 不重复）；单测断言 BOM | 两套 VM 通过 |
| 2 | `uv` 经 winget 安装失败：产品选路对 `portable` 包回退 `winget install`，winget 自行从 github.com 下载超时（且 Win10 干净镜像无 winget；msstore 源报错） | winget portable 包无法复用产品多源选路；microsoft store 源在干净离线环境不可用 | `uv` 改为 `download.type: githubRelease`（astral-sh/uv 官方 zip，多源选路）+ 新 `install.kind: userBinZip`（解压到 `%USERPROFILE%\.local\bin` 并幂等写 HKCU PATH）；兼容矩阵同步 | 两套 VM 通过 |
| 3 | Win10（无 git）Scoop 安装后 main bucket 切换失败：`git ... remote get-url` 找不到 git；且无 git 时 install.ps1 实际下载官方 zip，镜像未生效 | `SourceMirrorPostInstaller` 依赖 git 读取 remote；`ExecuteScoopAsync` 未考虑无 git 时 install.ps1 走 zip 分支只认 zipUrl | 无 git 时选优优先取带 `zipUrl` 的候选；bucket 改为直接解析 `.git/config`，非 git 桶（zip 安装）跳过切换并保留安装时镜像；official/gh-proxy 候选补 `zipUrl` | 两套 VM 通过 |
| 4 | Win10 某轮 Scoop 步骤失败：“全部下载线路失败：raw.githubusercontent.com SSL connection could not be established” | `routePolicy.mirrors[].hosts` 未包含 `raw.githubusercontent.com`，raw URL 没有镜像候选 | 两个代理镜像 hosts 增加 `raw.githubusercontent.com`（gh-proxy 可用） | 两套 VM 通过 |
| 5 | Win11 Scoop 步骤失败：选优误判官方最优，install.ps1 下载官方 zip 无法连接 | 镜像探测用 git 智能 HTTP 地址，gh-proxy 对 HEAD 返回 405 被误判不健康 | 带 `zipUrl` 的候选改为按实际 zip 产物探测健康度；新增单测 | 两套 VM 通过 |

夹具侧问题（非产品缺陷）：provision 脚本中文注释无 BOM 导致 PS 5.1 解析失败；probe 读取 `scoop.cmd config` 引用方式；gitee archive 在 guest 内返回 HTML 反盗链页（已改用 gh-proxy 官方 zip 作为候选 zipUrl 来源）。

## 4. 单测与构建

- `dotnet build DesktopOps.sln`：0 错误 0 警告。
- `DesktopOps.Infrastructure.Tests`：1299/1299 通过（软件相关 85/85，新增/调整：userBinZip 解压与 PATH、Scoop BOM、无 git zip 选优、bucket 无 git 跳过与 `config` 解析、zipUrl 探测）。
- `DesktopOps.Core.Tests`：719/719 通过。

## 5. 环境与边界说明

- Win10 22H2 干净镜像无 winget，但本次改动后的 `scoop/uv/ww-climanager` 安装链路已不依赖 winget；首轮曾作为夹具安装 winget 1.6（+Windows App Runtime 1.8、UI.Xaml 2.7）验证 uv 旧方案确实失败，随后随快照回滚清除。
- 两台 VM 均无 git，故 git clone 路径与 `.git/config` 不匹配时的 `scoop bucket rm/add` 分支仅由单测覆盖；zip 路径已实测。
- `ww-climanager` 的“已安装”状态检测（无注册表卸载项）不在本次范围。
- 证据：`artifacts/software-vm-test/evidence/{win10-22h2,win11-26h2}/`（`probe-result.json`、`probe.log`、`app.png`、`app-probe.json`、`post-state.json`、`provision.log`、`run-probe.log`）。
- 工作区：产品改动（未提交）涉及 `docs/manifests-schema.md`、`manifests/software/catalog.yaml`、`SoftwareCatalogModels.cs`、`SoftwareInstallService.cs`、`SourceMirrorPostInstaller.cs`、`SourceMirrorSelector.cs` 及对应 4 个测试文件；`artifacts/` 已被 .gitignore 忽略。两台 VM 已回滚到各自 `*-verified` 快照并关机。

---

# 第二轮回归：pip CN 源测速选优 + uv 走 pip + pwsh 补全（2026-12-28）

- 基线：`dev @ 7f44547` + 本次未提交改动（`pip-index` 镜像组/`install.kind: pip`、`SourceMirrorSelector` CN 优先与 `probeUrl`、`postInstall.pwshCompletion`、`ProcessRequest.Environment`）
- 夹具：`artifacts/software-vm-test/probe` 更新为依次真实执行 `python → scoop → uv → ww-climanager → clink`（每步走 `InstallPackageAsync`，再重跑 scoop/ww 幂等并读取快照）；第一轮证据已归档到 `artifacts/software-vm-test/evidence-round1/`
- 两台 VM 均从 `*-verified` 快照恢复、占用 `172.16.20.10`，不安装 git，无 PowerShell 7

## 逐系统结果

| 检查项 | Win10 22H2（19045） | Win11 26H2（26300） |
| --- | --- | --- |
| 清单加载 76 项 + Planner（uv/pip kind，ww/uv dependsOn） | 通过 | 通过 |
| python 安装（3.15.3）+ postInstall pip 源配置 | 通过 29.6s：`global.index-url → aliyun`，`%APPDATA%\pip\pip.ini` 写入，生成 `pip.ps1`（898B） | 通过 35.8s：同左 |
| scoop 安装 + 选源 + 写源 | 通过 64.3s：本体 gh-proxy（zip）、main gh-proxy；`SCOOP_REPO → nju`，bucket zip 保留安装镜像 | 通过 65.9s：同左 |
| uv（`install.kind: pip`，pip-index 测速选优） | 通过 20.3s：`global.index-url 已是当前最优源（aliyun）`；落盘 `C:\Program Files\Python315\Scripts\uv.exe`，`uv 0.14.0`；生成 `uv.ps1`（734483B） | 通过 17.4s：同左 |
| ww-climanager（`--default-index` + uvTool 校验） | 通过 9.5s：`uv tool install ww-manager --default-index https://mirrors.aliyun.com/pypi/simple`；`ww-manager v2.5.7`；生成 `ww.ps1`（802B） | 通过 10.3s：同左 |
| 新终端 `ww` 回显（cmd + PowerShell，注册表 PATH 刷新） | 通过：均非 "不是内部或外部命令"，输出 Usage | 通过：同左 |
| clink 安装 → pwshCompletion zshStyle | 通过 86.3s：`Profile.ps1` 写入 PSReadLine 受管区块（Tab MenuComplete、上下键 HistorySearch、≥2.2 时 ListView 历史预测） | 通过 82.6s：同左 |
| detect.filePaths（uv）装前/装后 | false → true | false → true |
| 幂等重跑（scoop / ww） | 通过：scoop 跳过安装且源不变；ww 重新校验并生成补全 | 通过：同左 |
| App 软件页加载（新发布覆盖） | 通过：截图显示软件安装页、76 项/已选 20/已检测 4 项已安装 | 通过：76 项/已选 20/已检测 5 项已安装 |
| probe 总耗时 | 232s | 250s |

两台 VM 选优结果一致命中 `aliyun`（`https://mirrors.aliyun.com/pypi/simple`），`PIP_INDEX_URL` / `UV_DEFAULT_INDEX` 均未预设；`python -m pip config get global.index-url` 与 `pip.ini` 内容一致。`Profile.ps1` 经 PowerShell 语法解析器校验 `parseErrors=0`；`completions` 目录最终同时存在 `pip.ps1`、`uv.ps1`、`ww.ps1`；后续 postInstall（clink 的 zshStyle 区块更新）重写受管区块后已有补全脚本保留、`Profile.ps1` 无重复标记；区块外用户自定义内容保留由单测覆盖验证。

## 本轮实测发现并修复的问题

| # | 现象 | 根因 | 修复 |
| --- | --- | --- | --- |
| 1 | Win10 首次执行 python 后 postInstall 与 `uv` 安装报退出码 9009（`Python was not found but can be installed from the Microsoft Store`），`uv`/`pip` 配置与补全全部失败 | 当前进程 PATH 前部存在 `%LOCALAPPDATA%\Microsoft\WindowsApps\python.exe` 商店空壳别名，解析器命中它而不是刚装好的 `C:\Program Files\Python315\python.exe` | `SoftwareExecutableResolver.ResolvePythonExecutable` 改为优先注册表 `PythonCore` 与 `%ProgramFiles%\Python3*`，PATH 搜索跳过 `Microsoft\WindowsApps`；`ResolveUvExecutable` 收敛到共享解析器（Python Scripts 优先） |
| 2 | `ww` 的 pwsh 补全生成失败：`ww --show-completion powershell` 退出码 1，stderr `Shell  not supported.` | ww-manager 2.5.7 使用 Typer 0.30，非交互父进程（SoftwareProbe/DesktopOps 直接拉起）下 shellingham 无法识别当前 shell | `ProcessRequest` 新增 `Environment`（仅子进程生效）；`ShellCompletionPostInstaller` 对 ww 先试 `--show-completion powershell`，失败后回退 `_WW_COMPLETE=source_powershell` + 无参执行，成功生成 `ww.ps1` |

修复后从干净快照完整重测两台 VM 全部通过；最终单测与构建：`dotnet build DesktopOps.sln` 0 错 0 警告，Infrastructure 1311/1311、Core 719/719 通过。

## 边界与遗留

- 两台 VM 快照均未安装 PowerShell 7（`pwsh` 不存在），因此 `Profile.ps1` 通过 PowerShell 语法解析与文件内容校验，未在真实 pwsh 7 会话中加载；`Restricted` 执行策略提示分支仅在单元测试覆盖（VM 内 Windows PowerShell 5.1 默认 Restricted 实测同样阻止 dot-source profile，与该提示一致）。
- `uv.ps1` 体积约 734KB（uv 官方生成的全量补全脚本），仅影响 profile 目录占用。
- `ww` 补全在无交互 shell 的生成上下文需回退 Click 兼容环境变量；真实用户在 pwsh 中交互执行 `ww --show-completion` 可自行生成。
- 证据：`artifacts/software-vm-test/evidence/{win10-22h2,win11-26h2}/`（`probe-result.json`、`probe.log`、`post-state.json`、`app.png`、`provision.log`、`run-probe.log`、`collect.log`、`launch-app.log`）；两台 VM 测试后均已回滚 `*-verified` 快照并保持关机。
