# 界面设计系统（GNOME × Material 3 融合）

本文档记录 DesktopOps Assistant 的界面设计决策与实现约束。界面 100% 使用 WinUI 3（Windows App SDK 2.7.0）实现，"GNOME 观感"由 WinUI 3 自身的资源字典、模板与动效能力组合而成，不引入任何额外 UI 框架。

## 1. 分层裁决

| 维度 | 归属 | 落地方式 |
|---|---|---|
| 外壳与骨架 | GNOME / libadwaita | 自绘 HeaderBar、左侧导航侧栏、页面最大宽度居中、步骤分段切换器（AdwViewSwitcher 式） |
| 布局与文案 | GNOME | 留白节奏、卡片分组、直白文案、键盘可达 |
| 色彩与质感 | Material 3 | 由种子色生成的 tonal 角色（Primary / Surface / Container 系列）、胶囊按钮、填充式文本字段、MD3 圆角（12 / 16 / Full） |
| 动效 | GNOME | 页面交叉淡化（160–180ms，CubicEase EaseOut）、分段渐隐圆环加载动画、无涟漪、无共享轴转场 |

原则：两者冲突时，**行为与节奏按 GNOME，颜色与层次按 MD3**；不追求像素级复刻任何一方。

## 2. 资源体系

```text
Design/Tokens/Md3ColorTokens.xaml   运行时可变的 Md3.Color.*（默认值 = 默认蓝种子生成）
Design/Tokens/Md3ShapeTokens.xaml   圆角：ExtraSmall / Small / Medium / Large / Full
Design/Tokens/Md3TypographyTokens.xaml
Design/Tokens/Md3SpacingTokens.xaml
Themes/GnomeTheme.xaml              Light / Dark 两份词典（键集合必须完全一致）
Themes/Step8OptimizeStyles.xaml     优化步骤专用样式
Strings/*.xaml                      用户可见中文文案（CS 代码中不写中文界面文案）
```

- `GnomeTheme.xaml` 的 `Light` / `Dark` 词典通过 `ThemeResource Md3.Color.*` 做语义映射：覆盖 WinUI 2.7.0 `generic.xaml` 的 Fluent 资源键（`TextFillColor*`、`ControlFillColor*`、`SubtleFillColor*`、`AccentFillColor*`、`ProgressBar*`、`InfoBar*`、`ListViewItem*`、弹层 `ContentDialog*` / `Flyout*` / `MenuFlyout*` / `ToolTip*` / `AutoSuggestBox*` 等），并定义 `Gnome.*` 自有键（窗口、侧栏、卡片、状态层按钮、标题栏关闭按钮）。
- 覆盖 Fluent 资源键时必须核对 `generic.xaml` 中的**类型**：模板的 `ColorAnimation` 目标要求 `Color` 型键，覆盖为 `SolidColorBrush` 会运行时报错；只有 `Brush` 型键才可覆盖为画刷。
- 视图层（`Views/`、`Controls/`、`MainWindow.xaml`）禁止出现 `#RRGGBB` 颜色字面量，颜色一律引用主题资源。

## 3. 动态取色

1. **壁纸取色（莫奈全套，默认）**：`DesktopWallpaperSampler` 读取当前壁纸（`HKCU\Control Panel\Desktop\WallPaper`，回退 `TranscodedWallpaper`），缩放到 ≤64×64 解码为像素并过滤非不透明像素；`CelebiQuantizer`（官方 QuantizerWu 5-bit 直方图 + QuantizerWsmeans 加权 k-means，128 色）量化主色，`MonetScore` 按官方 Score（±14° 邻域色相人口 × 彩度打分，90°→15° 强制色相间隔，取前 4 个候选）选种；WSMeans 随机初始化使用固定种子的 mulberry32（`DeterministicRandom`），结果确定且与官方库逐位一致。无合格候选（如纯灰壁纸）时回退到系统强调色链。
2. **回退链**：壁纸种子 → 系统强调色（`UISettings`）→ 默认蓝 `0xFF00639B`。用户可在「外观」页改为"系统强调色"或"自定义种子色"（6 位十六进制，强制不透明）。
3. **9 种方案 × 4 档对比度**：`DynamicSchemeFactory` 按官方 9 种 `Variant`（TonalSpot / Neutral / Vibrant / Expressive / Fidelity / Content / Rainbow / FruitSalad / Monochrome）构造 5 条色调板，经 `MaterialDynamicColors`（49 个角色，含 `SurfaceTint` 与 12 个 Fixed 角色）、`DynamicColor` 与 `ContrastCurve` 解析，支持 `contrastLevel` -1 / 0 / 0.5 / 1。`Md3Scheme.FromSeed(seed, isDark)` 保持 TonalSpot + 标准对比度；`Md3Scheme.FromSeed(seed, isDark, variant, contrastLevel)` 供外观页使用。`Md3Tokens.Build` 展开 49 角色 + 状态层共 59 个 `Md3.Color.*` 键。
4. **运行时刷新**：`ThemeService` 按外观设置中的种子来源、方案与对比度生成 `Md3Scheme` → `Md3Tokens.Build` 写入 `Md3.Color.*` 资源；窗口激活时按壁纸文件指纹（`LastWriteTicks ^ (Length << 17)`）判断是否需要重新采样；系统强调色变化与外观设置变化即时重算。
5. **官方对齐与黄金向量**：以 `@material/material-color-utilities@0.3.0` 为 oracle，`scripts/monet-oracle/gen.mjs`（临时下载便携 Node 运行，`node_modules` 不入库）生成 `tests/DesktopOps.Core.Tests/Design/MaterialColor/Fixtures/` 下 `score.json`、`keycolors.json`、`schemes.json`；测试对 Score、量化结果与 324 组方案 × 49 角色逐值比对。

## 4. 控件与动效规范

- **按钮**：全胶囊（`Md3.Shape.Full`）；Accent（填充主色）、Outlined、Text（透明 + 状态层）、Icon（32×32 圆形状态层）。状态层：悬浮 8%（`OnSurfaceHover`）、按下 12%（`OnSurfacePressed`）、禁用 38% 不透明度。自定义背景按钮使用 `Gnome.SubtleButtonTemplate`，避免 Fluent 模板硬编码全局状态键。
- **输入**：TextBox / PasswordBox / ComboBox 填充式，底部指示线常态 1px、聚焦 2px 主色；圆角 ExtraSmall。
- **选择**：CheckBox / RadioButton 选中态主色；ToggleSwitch 主色轨道；ListView 行圆角 12，选中态 SecondaryContainer。
- **浮层**：对话框 / Flyout / MenuFlyout / ToolTip / AutoSuggestBox 下拉统一 SurfaceContainerHigh 容器 + OutlineVariant 细描边，圆角 12（`OverlayCornerRadius`）。
- **反馈**：InfoBar 语义色（Primary / Success / Warning / Error 容器）；进度条为 `GnomeProgressBar`（8px 胶囊，不确定态滑动胶囊）；加载指示器 `GnomeSpinner` 采用 libadwaita `AdwSpinner` 风格（淡色圆环轨道 + 圆头活动圆弧旋转伸缩），替代全部 Fluent `ProgressRing`。
- **页面转场**：主框架与向导子框架均为内容淡入（主框架 180ms，向导 160ms，CubicEase EaseOut），不使用 Fluent 的 `NavigationThemeTransition`。
- **外壳**：自绘 48px HeaderBar + 窗口拖拽区；右侧最小化 / 最大化（还原）/ 关闭为 36×32 胶囊状态层按钮，关闭按钮悬浮/按下为 Error 底 + OnError 图标。窗口最小 760×560；宽度小于 900 时侧栏以抽屉覆盖。侧栏分「系统重装」「重装后执行」两组，底部为「日志 / 设置」，快捷键 `Ctrl+1..8`（执行 / 部署向导 / 执行中心 / 软件安装 / 系统清理 / 小工具 / 日志 / 设置）。
- **字体**：全局 `Gnome.DisplayFont`（JetBrains Mono NF + BlueakaBetaGBK + Segoe UI 回退）；终端 `Gnome.TerminalFont`（JetBrains Mono NF + AR FangXinShuH7GBK/文鼎方新书 + Segoe UI 回退）；图标使用系统 `SymbolThemeFontFamily`。随包字体在 WinUI 初始化前按当前用户注册；XAML 中必须使用 DirectWrite 排版族名（`BlueakaBetaGBK`、`AR FangXinShuH7GBK`），不要写 GDI 旧式族名（`BlueakaBetaGBK DemiBold`、`文鼎方新书H7GBK_H`），否则 WinUI 3 会回落系统字体。
- **焦点环**：`FocusVisualPrimaryBrush` = 主色，`FocusVisualSecondaryBrush` = Surface。

## 5. 可访问性

- 导航按钮、标题栏按钮、关键列表均设置 `AutomationProperties.Name`（标题栏最大化/还原随状态更新），导航项提供 `AutomationProperties.AcceleratorKey`。
- 文本对比由 MD3 tonal 角色保证（On* 配对）；禁用态用 38% 不透明度而非低对比灰。

## 6. 守卫测试

`tests/DesktopOps.Core.Tests` 固化以下约束：

- `Ui/ThemeGuardTests`：App 全部 XAML 的 `StaticResource` / `ThemeResource` 引用必须在项目或 WinUI `generic.xaml` 中可解析；`GnomeTheme.xaml` 的 Light / Dark 词典键集合一致；视图/控件 XAML 不含硬编码色值。
- `Design/MaterialColor/*`：`MonetScoreGoldenTests` / `QuantizerGoldenTests` / `DynamicSchemeGoldenTests`（官方 oracle 黄金向量）、`WallpaperSeedExtractorTests`、`Md3AppearanceResolverTests`、`Md3SchemeTests`、`Md3TokensTests`、`HctEngineTests`：取色、回退链、9 方案 × 4 对比度与 49 角色调色板生成。

## 7. 发布与性能基线（2026-12-23，Release win-x64 自包含）

- 发布命令：`dotnet publish src/DesktopOps.App/DesktopOps.App.csproj -c Release`（解包、WinAppSDK 自包含）。
- 产物自检：`publish/` 含 `DesktopOps.App.exe`、`DesktopOps.App.pri`、`App.xbf`、`MainWindow.xbf`、`Themes/GnomeTheme.xbf`、`Views/*.xbf`、`Controls/*.xbf`（含新增 `AppearancePage.xbf`、`GnomeSpinner.xbf`），均为当次发布生成。
- 启动实测：从进程启动到主窗口就绪约 **0.54 s**；`app.started` → `selfcheck.completed` 约 **26 ms**（9 项通过）；启动后工作集约 **187 MB**（私有内存约 80 MB）。
- 日志确认：Release 下主题运行时正常初始化，无 `theme.wallpaper.failed` 等错误记录。
- 待补：多主题 × 多 DPI 截图验收（F5）需在桌面解锁后的交互会话中完成。

## 8. F5 实机视觉验收（2026-12-23，2560×1440 窗口，100% DPI）

- 浅色 × 壁纸取色（种子 `#599A35` / `#EB5494` 随壁纸变化）：主窗口、外观页、部署向导、执行中心、实时日志全部一致换色，无残留默认蓝；调色板色卡与实际控件颜色一致。
- 深色 × 壁纸取色 / 自定义种子（`#6750A4`）：页面、卡片、按钮、终端面板正常；修复了深色模式下侧栏选中项与向导步骤 chip 文字在浅色选中容器上看不清的问题（新增 `Gnome.SidebarItemSelectedForegroundBrush` / `Gnome.SwitcherSelectedForegroundBrush` 等 4 个键，并纳入 `Md3BrushAliases`）。
- 取色来源切换：壁纸取色 → 系统强调色（蓝 `#3A608F`）→ 自定义种子（输入框 + 8 个预设色块）均即时生效；「恢复默认外观」可还原为跟随系统 + 壁纸取色。
- `GnomeSpinner`：修复旋转轴心后绕中心匀速顺时针旋转，中性前景灰、12 根圆头短条渐隐，深浅主题均可见；外观页预览单独成行（加载指示 / 进度条）。
- 未覆盖项：125% / 150% DPI 与窄窗图标化侧栏未在本次实机切换（需修改系统显示缩放，未在用户机上执行），仅以 100% DPI 与代码路径核查代替；如需可在允许修改显示缩放时补测。

## 9. GNOME 定位层（S1–S3，2026-12-23）

定位：**GNOME 骨架 × MD3 调色**。窗口装饰、控件形态、键盘约定按 GNOME HIG；颜色仍全部来自 MD3 调色板（`Md3.Color.*` 与 `Md3BrushAliases` 不新增键，调色层零漂移）。

- **HeaderBar（S1）**：48px 三段式——左侧栏折叠按钮；中居中当前页面标题（`IsHitTestVisible=false`，不挡拖拽）；右主菜单（`快捷键 Ctrl+?` / `设置 Ctrl+,` / `关于`）+ 32×32 圆形扁平窗控（关闭悬停以 `Error` 圆强调）。拖拽区仍由底层 `DragRegion` 承担；系统窗控经 `OverlappedPresenter.SetBorderAndTitleBar(true, false)` 隐藏，避免与自绘窗控重叠（双击标题区最大化/还原、拖动与自绘窗控点击均由真实鼠标验证）。
- **形态（S2）**：新增 `Gnome.Shape.Control(8)` / `Gnome.Shape.Card(12)`；按钮、输入框、下拉、侧栏项、切换器统一 8px 圆角矩形，卡片 12px；图标按钮与窗控保留圆形。单视图至多一个主行动（确认页「生成」、镜像源页「获取并校验」降级为描边）；「高级设置」切换芯片纯文字，遵循图标/文字二选一。
- **快捷键（S3）**：`Ctrl+1..8` 切页、`F9` 折叠/展开侧栏、`Ctrl+,` 设置、`F10` 主菜单、`Ctrl+?` 快捷键总览对话框（分组：导航/窗口/视图，`Controls/ShortcutsDialog.xaml`，文案 `Strings/ShortcutStrings.xaml`）、`Ctrl+Q` 退出、`Ctrl+W` 关闭窗口。说明：当前无全局作业运行态，`Ctrl+Q/W` 与点击关闭按钮等价，直接关闭；`Alt+F4` 由 Windows 处理。
- **刻意取舍**：破坏性操作（格式化/写引导/DISM 变更）保留二次确认，不采用 HIG 的“可撤销优先”，依据产品安全底线。
- **仍未覆盖**：抽屉式侧栏（A2）、Toast 轻提示（A3）、宽屏正文 `MaxWidth`（A1）、reduced-motion（A5）、Adwaita symbolic 图标集（不做）。

### 9.1 A 档补充（2026-12-23）

- **A1 宽屏自适应**：部署向导、系统优化、软件安装与镜像来源页不再使用固定最大宽度，正文随窗口宽度自适应铺满（参考 NyarchCustomize 的填充式网格思路）；优化阶段卡片内条目网格按实际宽度 1–4 列自动排布，长清单改为流式换行而非窄列堆叠。`app.manifest` 已声明 `PerMonitorV2`。125% / 150% DPI 实机未切换（需改系统显示缩放）。
- **A2 抽屉侧栏**：窗口 < 900px 自动收起侧栏，F9/左侧按钮以 230px 抽屉覆盖内容并加遮罩（点击遮罩或导航后关闭）；回到 ≥ 900px 自动重新停靠；窗口最小尺寸放宽到 760×560。
- **A3 Toast**：新增 `Controls/GnomeToast.xaml`（底部居中胶囊、150ms 淡入/200ms 淡出、2.5s 停留，`LiveSetting=Polite`）；已接入外观页「重新取色 / 应用自定义种子 / 恢复默认外观」三处成功提示。
- **A4 排版与转场**：Title/Subtitle 收紧字距、Caption 略放宽；主导航与向导步骤按前进/后退方向 12–16px 轻移入 + 淡入（160–180ms）。
- **A5 减弱动效与无障碍**：`Services/MotionPreferences` 读取系统 `UISettings.AnimationsEnabled`，关闭时页面转场与 Toast 直接切换；`GnomeSpinner`（AdwSpinner）按上游规范例外继续旋转以表明应用未卡死；预设色块与优化页信息按钮补齐 `AutomationProperties.Name`。

## 11. GNOME 51 外壳与 MD3 视觉层（2026-12-24）

- **双层次定位**：窗口外壳、导航分组、设置结构、快捷键与加载动画按 GNOME 51 规范组织；按钮、输入框、卡片、颜色与调色仍保留 MD3（Material You）视觉层。
- **左侧导航结构**：`系统重装`（执行 / 部署向导 / 执行中心）与 `重装后执行`（软件安装 / 系统清理 / 小工具）两个分组，底部通用区放 `日志 / 设置`；窄窗抽屉与 F9 行为不变。
- **设置页**：原「外观」页更名为「设置」（`SettingsPage` / `SettingsStrings.xaml`），按外观模式、颜色与取色、方案与对比度、预览与组件分组；保留全部壁纸/系统/自定义取色与莫奈方案功能。
- **新入口**：`SoftwareInstallPage` 已接入软件清单（`manifests/software/catalog.yaml`）：顶部 `PageHeader` + 安装概览卡片（状态、已选汇总、生成计划/自动下载所选、进度）+ 底线 `InfoBar` + 按 P0–P6 阶段分组的折叠卡片（与「系统优化」阶段卡片一致的交互：标题栏带折叠箭头、阶段说明与已选计数胶囊，点击展开/收起，默认展开第一阶段）+ 条目列表；条目卡片以 MD3 tonal 胶囊明示「分类 / 分组 / 阶段」、来源、开发者/互斥/手动下载徽标与本地安装包提示（eNSP）。软件采用“先自动下载、再由用户点击卡片上的『安装』按钮逐项执行”的两段式流程；可自动下载的条目改为官方直链/GitHub Release，需登录/授权的少数条目保留“打开官方页面”。进入页面后并行检测本机已安装版本与最新版本：卡片显示「已安装 / 可更新至 x.y.z」徽标与版本行，提供「刷新状态」「更新」「卸载」操作，顶部提供「一键更新」（弹窗列出待更新清单并确认后逐个下载安装）。`SystemCleanupPage` 已接入垃圾清理：顶部 `PageHeader` + 扫描概览卡片（只读扫描状态、已选汇总、重新扫描/取消/开始清理、进度）+ 底线 `InfoBar` + 按来源分组的折叠卡片（清理项含风险胶囊、需二次确认标记、预计大小与恢复说明），清理前弹出 `ContentDialog` 二次确认并列出具名清单；低/中风险项默认勾选，高风险项不默认勾选且须确认，扫描阶段在后台线程执行避免打开页面卡顿；Core 定义 `ISoftwareCatalogProvider`、`ISoftwarePlanner`、`ISoftwareInstallService`、`ISoftwareStatusService`、`ISystemCleanupService`。
- **系统优化页**：移除「信息密度（简略/详细）」切换，统一使用简化显示（仅显示名称与一句话影响说明，不展开注册表键名/服务名等技术细节）。
- **统一组件**：新增 `PageHeader`（标题/说明/右侧操作）与 `StatusPanel`（图标/标题/说明的居中状态卡片），简单页面页头统一使用 `PageHeader`。

## 10. 全套莫奈取色（2026-12-23）

- **量化与选种**：用官方 `QuantizerWu` + `QuantizerWsmeans`（Celebi）与 `Score` 替换旧的轻量 k-means/打分器；删除 `WallpaperColorQuantizer`、`MonetSeedScorer`。
- **动态配色**：新增 `DynamicSchemeFactory`（9 方案）、`DynamicScheme`、`DynamicColor`、`ToneDeltaPair`、`ContrastCurve`、`Contrast`、`DislikeAnalyzer`、`TemperatureCache`、`MaterialDynamicColors`（49 角色）。`Md3Scheme` 角色表由 36 扩至 49（新增 `SurfaceTint` 与 12 个 Fixed 角色），`Md3ColorTokens.xaml` 静态兜底按默认种子 `#00639B` 新规范重算；`Md3Tokens` 共 59 键。
- **外观页**：「调色方案」下拉（9 项）+「对比度」四档（减弱/标准/中等/高）+ 12 色卡预览；设置持久化到 `AppearanceSettings.SchemeVariant/ContrastLevel`；「恢复默认外观」一并复位。
- **规范差异说明**：对齐官方 DynamicColor（2021 规范 0.3.0）后，`OnPrimaryContainer` 等容器前景色由旧静态 Scheme 的 tone 10 调整为动态规范 tone 30，对比度仍 ≥ 4.5。
- **实机验收**：活力 + 高对比度、单色 + 减弱对比度切换后整窗即时换色；设置写入 `settings.json`；恢复默认后复位。未逐项截图覆盖全部 9 方案（其余由黄金向量逐值验证）。
