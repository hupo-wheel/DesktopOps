using System.Globalization;
using System.Text;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Images;

/// <summary>ISO 挂载/卸载失败；消息面向用户展示。</summary>
public sealed class IsoMediaException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">面向用户的消息。</param>
    public IsoMediaException(string message)
        : base(message)
    {
    }

    /// <summary>创建带内部异常的异常。</summary>
    /// <param name="message">面向用户的消息。</param>
    /// <param name="innerException">内部异常。</param>
    public IsoMediaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>ISO 挂载/卸载的 PowerShell 脚本模板；路径使用单引号转义。</summary>
public static class IsoMountScripts
{
    /// <summary>挂载脚本输出行前缀，后接盘符。</summary>
    public const string MarkerPrefix = "DESKTOPOPS_ISO=";

    /// <summary>生成挂载脚本；已挂载时复用现有挂载点。错误经 stdout 标记回传，避免 CLIXML 噪声。</summary>
    /// <param name="isoPath">ISO 完整路径。</param>
    /// <returns>PowerShell 脚本文本。</returns>
    public static string Mount(string isoPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        return "$ErrorActionPreference = 'Stop'" + Environment.NewLine
            + "$ProgressPreference = 'SilentlyContinue'" + Environment.NewLine
            + "$p = " + Quote(isoPath) + Environment.NewLine
            + "try {" + Environment.NewLine
            + "$img = Get-DiskImage -ImagePath $p -ErrorAction SilentlyContinue" + Environment.NewLine
            + "if (-not $img -or -not $img.Attached) { $img = Mount-DiskImage -ImagePath $p -PassThru -ErrorAction Stop }" + Environment.NewLine
            + "$letter = ($img | Get-Volume).DriveLetter" + Environment.NewLine
            + "if (-not $letter) { throw 'ISO 已挂载但未分配盘符。' }" + Environment.NewLine
            + "Write-Output ('" + MarkerPrefix + "' + $letter)" + Environment.NewLine
            + "} catch {" + Environment.NewLine
            + "Write-Output ('" + IsoMountFailureText.ErrorMarkerPrefix + "' + $_.Exception.Message)" + Environment.NewLine
            + "exit 1" + Environment.NewLine
            + "}" + Environment.NewLine;
    }

    /// <summary>生成卸载脚本。</summary>
    /// <param name="isoPath">ISO 完整路径。</param>
    /// <returns>PowerShell 脚本文本。</returns>
    public static string Dismount(string isoPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        return "$ErrorActionPreference = 'Stop'" + Environment.NewLine
            + "$ProgressPreference = 'SilentlyContinue'" + Environment.NewLine
            + "try {" + Environment.NewLine
            + "Dismount-DiskImage -ImagePath " + Quote(isoPath) + Environment.NewLine
            + "} catch {" + Environment.NewLine
            + "Write-Output ('" + IsoMountFailureText.ErrorMarkerPrefix + "' + $_.Exception.Message)" + Environment.NewLine
            + "exit 1" + Environment.NewLine
            + "}" + Environment.NewLine;
    }

    private static string Quote(string value)
        => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}

/// <summary>一次 ISO 挂载的结果。</summary>
/// <param name="IsoPath">ISO 完整路径。</param>
/// <param name="DriveRoot">挂载的卷根（如 E:\）。</param>
/// <param name="InstallImagePath">定位到的 sources\install.wim 或 install.esd 完整路径。</param>
/// <param name="OsWarning">版本兼容性警告（如 Windows 7 在新平台 CPU 上无法安装）；无警告时为 null。</param>
/// <param name="OsInfo">安装映像记录的 Windows 版本；无法识别时为 null。</param>
public sealed record IsoMountResult(
    string IsoPath,
    string DriveRoot,
    string InstallImagePath,
    string? OsWarning = null,
    ImageOsInfo? OsInfo = null);

/// <summary>挂载 ISO 并定位安装映像；经 IProcessRunner 执行 PowerShell，可 mock 与审计。</summary>
public sealed class IsoMediaMounter
{
    private const string PowerShellFileName = "powershell.exe";
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(2);

    private readonly IProcessRunner _processRunner;
    private readonly Func<string, string?> _locateImage;
    private readonly Func<string, string?> _describeLinux;
    private readonly Func<string, string?> _describePe;
    private readonly Func<string, string?> _describeLegacy;
    private readonly Func<string, ImageOsInfo?> _readOsVersion;
    private readonly Func<string, string?> _describeEuler;
    private readonly Func<string, string?> _describeDeepin;
    private readonly Func<string, string?> _describeTencentOs;

    /// <summary>创建挂载器。</summary>
    /// <param name="processRunner">进程执行器。</param>
    /// <param name="locateImage">介质根到安装映像路径的定位委托（默认扫描 sources\install.wim/esd，便于单测替换）。</param>
    /// <param name="describeLinuxImage">Linux 发行版探测委托（默认扫描常见 Linux 布局与卷标，便于单测替换）。</param>
    /// <param name="describePeImage">PE 启动盘探测委托（默认按 EasyU/FirPE 等真实布局识别，便于单测替换）。</param>
    /// <param name="describeLegacyImage">Windows 2000/XP/2003 旧版介质探测委托（默认检查 I386\TXTSETUP.SIF，便于单测替换）。</param>
    /// <param name="readOsVersion">安装映像 Windows 版本读取委托（默认解析 WIM/ESD 头部 XML，便于单测替换）。</param>
    /// <param name="describeEulerImage">华为欧拉介质探测委托（默认解析 .treeinfo、卷标与 openEuler GPG 标记，便于单测替换）。</param>
    /// <param name="describeDeepinImage">深度操作系统介质探测委托（默认解析 .disk/info、DEEPIN_B 标记与卷标，便于单测替换）。</param>
    /// <param name="describeTencentOsImage">腾讯 TencentOS 介质探测委托（默认解析 .treeinfo 与卷标，便于单测替换）。</param>
    public IsoMediaMounter(
        IProcessRunner processRunner,
        Func<string, string?>? locateImage = null,
        Func<string, string?>? describeLinuxImage = null,
        Func<string, string?>? describePeImage = null,
        Func<string, string?>? describeLegacyImage = null,
        Func<string, ImageOsInfo?>? readOsVersion = null,
        Func<string, string?>? describeEulerImage = null,
        Func<string, string?>? describeDeepinImage = null,
        Func<string, string?>? describeTencentOsImage = null)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
        _locateImage = locateImage ?? (root =>
            MediaLocator.TryLocateAt(root, out var imagePath, out _) ? imagePath : null);
        _describeLinux = describeLinuxImage ?? LinuxIsoDetector.TryDetect;
        _describePe = describePeImage ?? PeIsoDetector.TryDescribe;
        _describeLegacy = describeLegacyImage ?? LegacySetupDetector.TryDescribe;
        _readOsVersion = readOsVersion ?? WimOsVersionReader.TryRead;
        _describeEuler = describeEulerImage ?? EulerIsoDetector.TryDescribe;
        _describeDeepin = describeDeepinImage ?? DeepinIsoDetector.TryDescribe;
        _describeTencentOs = describeTencentOsImage ?? TencentOsIsoDetector.TryDescribe;
    }

    /// <summary>挂载 ISO 并定位 sources\install.wim 或 sources\install.esd。</summary>
    /// <param name="isoPath">ISO 路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>挂载结果。</returns>
    /// <exception cref="IsoMediaException">文件不存在、挂载失败或 ISO 中未找到安装映像。</exception>
    public async Task<IsoMountResult> MountAndLocateAsync(
        string isoPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        var fullPath = Path.GetFullPath(isoPath);
        if (!File.Exists(fullPath))
        {
            throw new IsoMediaException("ISO 文件不存在：" + fullPath);
        }

        var driveRoot = await MountAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var imagePath = _locateImage(driveRoot);
        if (imagePath is null)
        {
            // 先探测再卸载：各类型线索依赖挂载中的目录结构与卷标。
            var euler = _describeEuler(driveRoot);
            var deepin = euler is null ? _describeDeepin(driveRoot) : null;
            var tencentOs = euler is null && deepin is null ? _describeTencentOs(driveRoot) : null;
            var linux = euler is null && deepin is null && tencentOs is null
                ? _describeLinux(driveRoot)
                : null;
            var legacy = euler is null && deepin is null && tencentOs is null && linux is null
                ? _describeLegacy(driveRoot)
                : null;
            var pe = euler is null && deepin is null && tencentOs is null && linux is null && legacy is null
                ? _describePe(driveRoot)
                : null;
            await DismountOrIgnoreAsync(fullPath, CancellationToken.None).ConfigureAwait(false);
            if (euler is not null)
            {
                throw new IsoMediaException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"检测到你选择的是华为欧拉系统安装镜像（{euler}）。本工具不支持 Linux，仅支持 Windows 安装镜像（sources\\install.wim 或 sources\\install.esd）。"));
            }

            if (deepin is not null)
            {
                throw new IsoMediaException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"检测到你选择的是深度操作系统（Deepin）安装镜像（{deepin}）。本工具不支持 Linux，仅支持 Windows 安装镜像（sources\\install.wim 或 sources\\install.esd）。"));
            }

            if (tencentOs is not null)
            {
                throw new IsoMediaException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"检测到你选择的是腾讯 TencentOS 安装镜像（{tencentOs}）。本工具不支持 Linux，仅支持 Windows 安装镜像（sources\\install.wim 或 sources\\install.esd）。"));
            }

            if (linux is not null)
            {
                throw new IsoMediaException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"检测到你选择的是 Linux 发行版镜像（{linux}）。本工具不支持 Linux，仅支持 Windows 安装镜像（sources\\install.wim 或 sources\\install.esd）。"));
            }

            if (legacy is not null)
            {
                throw new IsoMediaException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"检测到 {legacy}。本工具不支持 Windows XP 及更早的操作系统，不能安装，请选择 Windows 10/11 安装镜像。"));
            }

            if (pe is not null)
            {
                throw new IsoMediaException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"检测到你选择的是一个 PE 镜像（{pe}）。本工具需要包含 sources\\install.wim 或 install.esd 的完整 Windows 安装镜像，请重新选择。"));
            }

            throw new IsoMediaException("ISO 中没有找到 sources\\install.wim 或 sources\\install.esd。");
        }

        // 读取安装映像内记录的 Windows 版本：XP 及更早直接拒绝；Vista/7/8/8.1 在新平台 CPU 上无法安装，返回警告。
        var osInfo = _readOsVersion(imagePath);
        if (osInfo is { IsUnsupportedLegacy: true })
        {
            await DismountOrIgnoreAsync(fullPath, CancellationToken.None).ConfigureAwait(false);
            throw new IsoMediaException(osInfo.UnsupportedInstallMessage);
        }

        var osWarning = osInfo?.CpuWarningMessage;

        return new IsoMountResult(fullPath, driveRoot, imagePath, osWarning, osInfo);
    }

    /// <summary>卸载 ISO。</summary>
    /// <param name="isoPath">ISO 路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <exception cref="IsoMediaException">卸载失败。</exception>
    public async Task DismountAsync(string isoPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        await RunScriptAsync(IsoMountScripts.Dismount(isoPath), "卸载", cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> MountAsync(string fullPath, CancellationToken cancellationToken)
    {
        var result = await RunScriptAsync(IsoMountScripts.Mount(fullPath), "挂载", cancellationToken)
            .ConfigureAwait(false);
        foreach (var rawLine in result.StandardOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith(IsoMountScripts.MarkerPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var letter = line[IsoMountScripts.MarkerPrefix.Length..].Trim();
            if (letter.Length == 1 && char.IsAsciiLetterUpper(letter[0]))
            {
                return letter + ":\\";
            }
        }

        throw new IsoMediaException("ISO 已挂载但无法解析卷盘符，请确认镜像有效。");
    }

    private async Task DismountOrIgnoreAsync(string fullPath, CancellationToken cancellationToken)
    {
        try
        {
            await DismountAsync(fullPath, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 清理路径上的卸载失败不应掩盖原始错误
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    private async Task<ProcessResult> RunScriptAsync(
        string script,
        string action,
        CancellationToken cancellationToken)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var result = await _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = PowerShellFileName,
                Arguments =
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded
                ],
                Timeout = OperationTimeout
            },
            cancellationToken).ConfigureAwait(false);

        if (result.TimedOut)
        {
            throw new IsoMediaException(string.Create(
                CultureInfo.InvariantCulture,
                $"ISO {action}超时（{OperationTimeout.TotalSeconds:0} 秒）。"));
        }

        if (result.ExitCode != 0)
        {
            var detail = IsoMountFailureText.ExtractErrorMarker(result.StandardOutput)
                ?? IsoMountFailureText.ExtractErrorMessage(result.StandardError);
            if (IsoMountFailureText.IsUnusableImage(detail))
            {
                throw new IsoMediaException(IsoMountFailureText.UnusableImageMessage);
            }

            throw new IsoMediaException(string.Create(
                CultureInfo.InvariantCulture,
                $"ISO {action}失败（退出码 {result.ExitCode}）：{Truncate(detail)}"));
        }

        return result;
    }

    private static string Truncate(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= 300 ? trimmed : trimmed[..300] + "…";
    }
}
