# DesktopOps Assistant

> 哼，先说好——我才不是特意为你写的说明书呢。不过既然都点进来了，就勉为其难看一下吧。看懂了就快去做正事，别在这里浪费时间……才、才没有担心你会不会把电脑装坏呢！

一句话：**DesktopOps Assistant 是一个帮你“重装自己电脑的 Windows”的本地工具**。从检查环境、准备系统镜像、生成无人值守配置，到进 PE 安装、装完再做一遍系统配置，它都给你安排得明明白白。

> **先说底线**：它只服务**本地这台电脑**（测试时可以明确指定一台目标机，一次一台），**不是远程控制软件**。所有“会改系统”的操作都会先给你看计划、要你点头确认，默认只演练不动手。哼，才不会偷偷帮你格式化硬盘呢。

## 它到底能干嘛？

把它想成“重装系统的总管家”，大概流程是这样：

1. **先体检**：看看你是不是管理员、系统版本够不够、磁盘空间够不够、DISM 工具在不在……一共 9 项，有问题会提前告诉你。
2. **准备镜像**：从本地文件夹、局域网共享或网址获取 Windows 安装镜像；自动核对 SHA256、支持断点续传，同一个镜像只缓存一份。
3. **做配置**：在界面里填账户、电脑名、要不要加域、固定 IP、DNS 预设等，自动生成 `unattend.xml`（就是 Windows 安装时自动读的“答题卡”），还能逐条对比改了啥。
4. **先出计划（dry-run）**：真正动手前先生成“部署计划”给你审，只写计划文件，不动磁盘。
5. **PE 里安装**：配合定制的 WinPE 引导，重启进入 PE 后按计划装系统；确认串对不上就不干活（防手滑神器）。
6. **装完再优化**：安全基线、隐私遥测、开始菜单布局、电源、Windows Update 策略、软件/驱动/OEM 信息等一大堆配置项，清单驱动、可以反复跑、每项都有回滚说明。
7. **PE 定制**：拿合法的 FirPE 镜像做钩子注入，产出能让 DesktopOps 自动运行的 PE WIM。
8. **优化目录工具**：导入和检查 Dism++ 的优化数据（`optimize` 命令族）。

（有些词看不懂？没关系，往下看“怎么用”就行；想折腾细节再翻回来。）

## 下载和安装（普通用户看这里）

不用装 .NET、不用装 Visual Studio。去 [Releases 页面](https://github.com/hupo-wheel/DesktopOps/releases) 挑一个下载就行（真的，才没有催你）：

| 下载这个 | 适合谁 | 说明 |
|---|---|---|
| `DesktopOps-Setup-win-x64.exe` | 大多数人 | **安装版**：一路下一步，装到 `Program Files\DesktopOps`，开始菜单和桌面都会有图标，也带正常的卸载入口 |
| `DesktopOps-Portable-win-x64.zip` | 不想安装的人 | **便携版**：解压到一个文件夹，双击里面的 `DesktopOps.App.exe` 就能用，不写安装项 |

**用之前请确认：**

- 系统是 **Windows 10 / 11 64 位**（32 位别试了，不支持）。
- 启动时会弹管理员权限确认，点“是”就行——它需要管理员权限才能检查和管理系统设置，**这不是我故意为难你**。
- 工具里**不包含任何 Windows 镜像、PE 镜像、厂商软件或驱动**，这些要你自己准备。想白嫖？想得美，自备正版镜像啦。

## 它不会做什么（放心看）

- 不会远程控制别人的电脑，也不会偷偷连网执行什么。
- 不会自动重启你的电脑，不会自动格式化。
- 不会在你没点“确认”的情况下改 BCD 引导或动磁盘。
- 不会自动回滚——回滚说明都写好了，但后悔了得你自己动手（哼，谁让你乱点的）。
- 不会内置或下载任何版权镜像、厂商软件和驱动。

## 安全设计：默认拒绝，别指望它乱来

- 所有系统命令（DISM、pnputil、reg、secedit、bcdedit 等）都走统一出口：有日志、有退出码，能测试也能追溯。
- **改系统默认是关着的**：必须同时明确“不要演习”和“允许修改”两道开关才会真动手；命令行里 `--dry-run` 和 `--allow-mutations` 只能二选一，涉及红线的步骤还要逐条 `--approve`。
- 部署计划有确认串（形如 `DEPLOY-R-<磁盘>-<分区>-<卷标或序列号>-<容量GB>`）和 BCD 覆盖确认串 `BCD-OVERWRITE-OK`，PE 里对不上就直接拒绝。
- 每个步骤都能重复执行、能重入，并配有回滚说明。
- 密码、域凭据用 Windows DPAPI 加密存在本机，日志和报告会自动脱敏。想从日志里偷密码？做梦。
- 主程序启动就要求管理员权限（写死在程序清单里了）。

## 关于 FirPE（才、才不是想提它，只是必须说清楚！）

> 哼，别以为 PE 安装是凭空变出来的——**本程序是拿 FirPE 当作挂钩（hook）来装系统的**，才不是我们自己写了一个 PE 呢，想什么呢。

大致是这样运作的（才不是特意讲给你听，只是免得你误会）：

1. 程序**不自带 PE**，你要自己准备一份合法的 **FirPE ISO**（人家只是借用一下它的钩子，没有内置哦）。
2. `pe build` 会把 DesktopOps 的钩子脚本（`manifests/pe/assets/onBootFinished.cmd`）和载荷注入到 FirPE 的 WIM 里，借 FirPE 公开的 `pecmd.ini` hook 阶段，在 PE 启动收尾时自动把接力棒交给 DesktopOps。
3. 用定制好的 WIM 启动进入 PE 后，DesktopOps 才接着按部署计划干真正的活：分区、应用镜像、bcdboot 写引导、应用 `unattend.xml`……这才是“用 FirPE 作 hook 来安装系统”的意思。
4. 一句话分工：**FirPE 负责把 PE 跑起来，DesktopOps 负责在 PE 里把系统装好**。FirPE 不是本项目的组件，本工具和 FirPE 项目也没有任何官方关联，别乱认亲戚啊，真是的。

## 关于 PE 和第三方合规（这条要认真看！）

1. **PE 镜像、Windows 镜像要你自己合法获取**：本仓库和 Release 都不内置、不下载任何 PE/Windows 镜像、厂商软件或驱动。
2. 定制实现只是适配了 FirPE 公开的脚本钩子机制（`pecmd.ini` 内置 hook 阶段约定），**与 FirPE 项目没有任何官方关联**。
3. 用 FirPE 做出来的定制产物（含 FirPE 组件的 WIM）**不要跟着本仓库或 Release 一起分发**；如果确实要分发，请自己遵守 FirPE 的授权条款（LPL 2.0）以及其中各个第三方组件各自的许可，出了事别说是这个工具教的。
4. 注入的钩子脚本（`manifests/pe/assets/onBootFinished.cmd`）是本仓库自己写的纯 ASCII 脚本，同样按本仓库的 MPL 2.0 许可提供。

**免责声明**：本软件按 MPL 2.0 许可「按原样」提供，不附带任何担保（具体以 [LICENSE](LICENSE) 为准）。重装系统或修改配置可能导致数据丢失、开不了机，请先在虚拟机或能回滚的机器上验证好了再用于正式环境；使用风险由使用者自行承担，用坏了可别赖我。

## 想自己编译 / 改代码？（开发者看这里）

> 哼，不是真爱粉就别往下看了，用上面的安装包就够了。

环境：.NET 10 SDK（VS 2026 也可以）。懒得手动装环境的话，运行仓库里的引导脚本：

```powershell
# 1. 环境引导：自动安装 .NET 10 SDK、开发人员模式等（断网用 -Offline）
powershell -ExecutionPolicy Bypass -File .\scripts\bootstrap.ps1

# 2. 编译 + 跑测试
dotnet build DesktopOps.sln
dotnet test DesktopOps.sln

# 3. 启动界面（需要管理员权限）
src\DesktopOps.App\bin\Debug\net10.0-windows10.0.22621.0\win-x64\DesktopOps.App.exe
```

- 打安装包 / 便携包：`powershell -ExecutionPolicy Bypass -File .\scripts\package.ps1`（需要 7-Zip 和 Inno Setup，产物输出到 `artifacts\dist\`）。
- 更详细的环境要求、离线引导、发布与排错：看 [README-ENVIRONMENT.md](README-ENVIRONMENT.md)。

### 技术栈

| 项 | 版本 |
|---|---|
| 语言 / 框架 | C# 14 / .NET 10（`net10.0-windows10.0.22621.0`） |
| 界面 | WinUI 3 + Windows App SDK 2.7.0（主界面只认 WinUI 3，不用 WPF/WinForms/WebView2） |
| MVVM | CommunityToolkit.Mvvm 8.4.1 |
| 清单 | YAML（YamlDotNet 16.3.0），策略、软件、驱动、OEM 等全部由 `manifests/` 驱动 |
| 测试 | xUnit 2.9.3 + FluentAssertions 7.2.0 + Moq 4.18.4 |

### 仓库结构

```text
src/
  DesktopOps.App            WinUI 3 交互界面
  DesktopOps.Core           领域模型与编排
  DesktopOps.Infrastructure 系统调用（进程 / DISM / 注册表 / WinRM / PE 构建）
  DesktopOps.Plugins        provider 扩展
  DesktopOps.Agent          代理进程
  DesktopOps.Cli            命令行（remote / image / deploy / pe / optimize）
manifests/                  全部清单（p4b、p4c、p5、oem、optimize…）
scripts/                    bootstrap、打包、测试报告、凭据登记
tests/                      单元与集成测试
docs/testing/               测试报告与证据
```

## 许可证

本项目采用 [MPL 2.0（Mozilla Public License 2.0）](LICENSE) 开源——哼，才不是特意放宽给你们的，只是觉得这样比较合适而已：

- 随便用、随便改、随便商用，才不是在求你用呢。
- 但改了本项目受 MPL 覆盖的源码文件，就得继续按 MPL 2.0 把改动后的文件源码公开出来；分发可执行文件（比如 Release 里的安装包）时，也要按 MPL 2.0 的要求以合理方式提供对应源码。
- 文件里的版权与许可声明要保留，别想偷偷抹掉。
- 完整条款自己看 [LICENSE](LICENSE)，别装看不懂。

---

差不多就这些了。还有看不懂的地方……就再看一遍吧，笨蛋。哼，有问题可以去提 Issue，我、我有空会看的。
