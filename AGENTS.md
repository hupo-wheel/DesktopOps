\# DesktopOps 项目约束（Qoder CN 自动读取）

\- 环境：VS2026 + .NET 10（LTS）+ WinUI 3（Windows App SDK 2.x）+ CommunityToolkit.Mvvm。

\- 目标框架 net10.0-windows10.0.22621.0；解包自包含发布为主，MSIX 为辅；程序需管理员权限。

\- UI 只用 WinUI 3，禁止 WPF/WinForms/Electron/WebView2 作为主界面。

\- 分层：App(UI) / Core(领域与编排) / Infrastructure(系统调用) / Plugins(provider) / Agent / Cli。

\- 所有 DISM、pnputil、reg、secedit、msiexec 调用必须经 IProcessRunner 抽象，可 mock、有日志、有退出码。

\- 策略、软件、驱动、OEM 全部由 manifests/\*.yaml 驱动，禁止把清单写死在代码中。

\- 每个 Step 必须幂等、可重入、支持 dry-run；破坏性操作需二次确认与回滚说明。

\- 密码与域凭据用 DPAPI 加密，日志脱敏；不内置或下载任何厂商版权软件与驱动。

\- 交付节奏：先计划后编码；每阶段 dotnet build 零错误；核心逻辑配单元测试。

\- 不臆造 WinUI 3 / Windows App SDK API，不确定先查官方文档或 winapp CLI 模板。

\- 本机零环境（无 git、无 dotnet）：任何方案需配合 scripts/bootstrap.ps1，支持 -Offline。

