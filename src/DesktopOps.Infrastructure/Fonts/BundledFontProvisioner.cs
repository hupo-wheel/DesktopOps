namespace DesktopOps.Infrastructure.Fonts;

/// <summary>随应用打包的界面字体：文件与 HKCU 注册值名。</summary>
/// <param name="FileName">字体文件名。</param>
/// <param name="RegisteredName">用户字体注册表值名（与开发机手工安装一致）。</param>
public sealed record BundledFont(string FileName, string RegisteredName);

/// <summary>字体供给结果。</summary>
/// <param name="BundledCount">随包且实际存在的字体数。</param>
/// <param name="CopiedCount">本次复制到用户字体目录的文件数。</param>
/// <param name="RegisteredCount">本次新写入的注册表条目数。</param>
public sealed record BundledFontProvisionResult(int BundledCount, int CopiedCount, int RegisteredCount)
{
    /// <summary>本次是否对系统做了任何写入。</summary>
    public bool Changed => CopiedCount > 0 || RegisteredCount > 0;
}

/// <summary>
/// 把随应用打包的界面字体按当前用户安装：复制到 LOCALAPPDATA 字体目录、写 HKCU 注册表、
/// 加载进当前会话字体表并广播字体变更。字体缺失时目标机主题字体栈会整体回落，故启动时必须供给。
/// </summary>
public sealed class BundledFontProvisioner
{
    /// <summary>随应用分发的字体清单（与 src/DesktopOps.App/Assets/Fonts 一一对应）。</summary>
    public static IReadOnlyList<BundledFont> KnownFonts { get; } =
    [
        new("JetBrainsMonoNerdFont-Thin.ttf", "JetBrainsMono NF Thin (TrueType)"),
        new("JetBrainsMonoNerdFont-ThinItalic.ttf", "JetBrainsMono NF Thin Italic (TrueType)"),
        new("JetBrainsMonoNerdFont-ExtraLight.ttf", "JetBrainsMono NF ExtraLight (TrueType)"),
        new("JetBrainsMonoNerdFont-ExtraLightItalic.ttf", "JetBrainsMono NF ExtraLight Italic (TrueType)"),
        new("JetBrainsMonoNerdFont-Light.ttf", "JetBrainsMono NF Light (TrueType)"),
        new("JetBrainsMonoNerdFont-LightItalic.ttf", "JetBrainsMono NF Light Italic (TrueType)"),
        new("JetBrainsMonoNerdFont-Regular.ttf", "JetBrainsMono NF (TrueType)"),
        new("JetBrainsMonoNerdFont-Italic.ttf", "JetBrainsMono NF Italic (TrueType)"),
        new("JetBrainsMonoNerdFont-Medium.ttf", "JetBrainsMono NF Medium (TrueType)"),
        new("JetBrainsMonoNerdFont-MediumItalic.ttf", "JetBrainsMono NF Medium Italic (TrueType)"),
        new("JetBrainsMonoNerdFont-SemiBold.ttf", "JetBrainsMono NF SemiBold (TrueType)"),
        new("JetBrainsMonoNerdFont-SemiBoldItalic.ttf", "JetBrainsMono NF SemiBold Italic (TrueType)"),
        new("JetBrainsMonoNerdFont-Bold.ttf", "JetBrainsMono NF Bold (TrueType)"),
        new("JetBrainsMonoNerdFont-BoldItalic.ttf", "JetBrainsMono NF Bold Italic (TrueType)"),
        new("JetBrainsMonoNerdFont-ExtraBold.ttf", "JetBrainsMono NF ExtraBold (TrueType)"),
        new("JetBrainsMonoNerdFont-ExtraBoldItalic.ttf", "JetBrainsMono NF ExtraBold Italic (TrueType)"),
        new("ARFangXinShuH7GBK-HV.ttf", "文鼎方新书H7GBK_H (TrueType)"),
        new("Blueaka.ttf", "BlueakaBetaGBK DemiBold (TrueType)")
    ];

    private readonly IUserFontRegistrar _registrar;
    private readonly string _userFontsDirectory;

    /// <summary>创建字体供给器。</summary>
    /// <param name="registrar">字体注册后端。</param>
    /// <param name="userFontsDirectory">当前用户字体目录（默认 LOCALAPPDATA\Microsoft\Windows\Fonts，测试可覆盖）。</param>
    public BundledFontProvisioner(IUserFontRegistrar registrar, string? userFontsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(registrar);
        _registrar = registrar;
        _userFontsDirectory = userFontsDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "Windows",
                "Fonts");
    }

    /// <summary>幂等供给：缺失或版本不一致的字体才复制与注册，已安装时零写入。</summary>
    /// <param name="bundledFontsDirectory">随包字体目录（不存在时直接返回零结果）。</param>
    /// <returns>供给结果。</returns>
    public BundledFontProvisionResult Provision(string bundledFontsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bundledFontsDirectory);
        if (!Directory.Exists(bundledFontsDirectory))
        {
            return new BundledFontProvisionResult(0, 0, 0);
        }

        Directory.CreateDirectory(_userFontsDirectory);
        var bundled = 0;
        var copied = 0;
        var registered = 0;
        foreach (var font in KnownFonts)
        {
            var source = Path.Combine(bundledFontsDirectory, font.FileName);
            if (!File.Exists(source))
            {
                continue;
            }

            bundled++;
            var target = Path.Combine(_userFontsDirectory, font.FileName);
            var needsCopy = !File.Exists(target)
                || new FileInfo(target).Length != new FileInfo(source).Length;
            if (needsCopy)
            {
                File.Copy(source, target, overwrite: true);
                copied++;
            }

            var needsRegister = !string.Equals(
                _registrar.GetRegisteredPath(font.RegisteredName), target, StringComparison.OrdinalIgnoreCase);
            if (needsRegister)
            {
                _registrar.SetRegisteredPath(font.RegisteredName, target);
                registered++;
            }

            if (needsCopy || needsRegister)
            {
                _registrar.LoadFontResource(target);
            }
        }

        if (copied > 0 || registered > 0)
        {
            _registrar.NotifyFontsChanged();
        }

        return new BundledFontProvisionResult(bundled, copied, registered);
    }
}
