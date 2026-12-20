namespace DesktopOps.Infrastructure.Images;

using DesktopOps.Core.Images;

/// <summary>install.wim / install.esd 中记录的 Windows 版本。</summary>
/// <param name="Major">主版本号。</param>
/// <param name="Minor">次版本号。</param>
/// <param name="Build">内部版本号。</param>
/// <param name="DisplayName">镜像显示名（可选）。</param>
/// <param name="IsServer">是否为 Windows Server 镜像（按全部索引的名称/版本类别判定）。</param>
public sealed record ImageOsInfo(int Major, int Minor, int Build, string? DisplayName = null, bool IsServer = false)
{
    /// <summary>可读的系统名称，如 Windows 7、Windows 11。</summary>
    public string FriendlyName => (Major, Minor) switch
    {
        (5, 0) => "Windows 2000",
        (5, 1) => "Windows XP",
        (5, 2) => "Windows XP x64 / Server 2003",
        (6, 0) => "Windows Vista",
        (6, 1) => "Windows 7",
        (6, 2) => "Windows 8",
        (6, 3) => "Windows 8.1",
        (10, 0) when Build >= 22000 => "Windows 11",
        (10, 0) => "Windows 10",
        _ => "Windows"
    };

    /// <summary>Windows XP 及更早（NT 5.x）：本工具不支持，禁止安装。</summary>
    public bool IsUnsupportedLegacy => Major < 6;

    /// <summary>Windows Vista / 7 / 8 / 8.1（NT 6.x）：锐龙 / 酷睿 8 代及以上处理器无法安装，需要提示。</summary>
    public bool IsLegacyCpuWarning => Major == 6;

    /// <summary>Windows 7 / 8 / 8.1（NT 6.1–6.3）：AMD 锐龙 / 英特尔酷睿 8 代及以上处理器没有官方驱动。</summary>
    public bool IsLegacyWindowsPlatform => Major == 6 && Minor >= 1;

    /// <summary>版本号文本，如 6.1.7601。</summary>
    public string VersionText => $"{Major}.{Minor}.{Build}";

    /// <summary>是否为 Windows 7（NT 6.1）。</summary>
    public bool IsWin7 => Major == 6 && Minor == 1;

    /// <summary>XP 及更早镜像的拒绝文案。</summary>
    public string UnsupportedInstallMessage => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"检测到 {FriendlyName}（{VersionText}）安装镜像。本工具不支持 Windows XP 及更早的操作系统，不能安装，请改用 Windows 10/11 安装镜像。");

    /// <summary>Vista / 7 / 8 / 8.1 的处理器兼容提示；其他版本返回 null。</summary>
    public string? CpuWarningMessage => (Major, Minor) switch
    {
        (6, 1) => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"检测到 Windows 7（{VersionText}）镜像：AMD 锐龙系列 / 英特尔酷睿 8 代及以上处理器没有官方驱动支持；新平台安装需离线注入 USB 3.0 / NVMe / AHCI 驱动并开启 CSM 传统引导，否则首次启动可能蓝屏或键鼠失灵，请谨慎选择。"),
        (6, _) => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"检测到 {FriendlyName}（{VersionText}）镜像：AMD 锐龙系列 / 英特尔酷睿 8 代及以上处理器不能安装该系统；如果您要在该平台上安装，没有驱动程序，请谨慎选择。"),
        _ => null
    };
}

/// <summary>
/// 读取 WIM/ESD 中记录的 Windows 版本：XML 资源位于文件尾部且未压缩（UTF-16LE，可能带 BOM），
/// 按 UTF-16/UTF-8 的 &lt;WIM&gt; 签名在尾部区域直接定位，不依赖不同封盘工具写法不一致的头部资源描述符。
/// </summary>
public static class WimOsVersionReader
{
    private const long TailScanLimitBytes = 8L * 1024 * 1024;
    private const int XmlReadLimitBytes = 512 * 1024;
    private static readonly byte[] Utf16Signature = [0x3C, 0x00, 0x57, 0x00, 0x49, 0x00, 0x4D, 0x00, 0x3E, 0x00];
    private static readonly byte[] Utf8Signature = [0x3C, 0x57, 0x49, 0x4D, 0x3E];

    /// <summary>读取镜像文件中第一个索引的 Windows 版本信息。</summary>
    /// <param name="imagePath">install.wim 或 install.esd 的完整路径。</param>
    /// <returns>版本信息；文件无效或无法解析时返回 null（不做任何拦截）。</returns>
    public static ImageOsInfo? TryRead(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        try
        {
            using var stream = File.OpenRead(imagePath);
            if (stream.Length < 0xD0)
            {
                return null;
            }

            Span<byte> magic = stackalloc byte[8];
            stream.ReadExactly(magic);
            if (!HasWimMagic(magic))
            {
                return null;
            }

            var tailStart = Math.Max(0L, stream.Length - TailScanLimitBytes);
            var tailLength = (int)(stream.Length - tailStart);
            var tail = new byte[tailLength];
            stream.Seek(tailStart, SeekOrigin.Begin);
            stream.ReadExactly(tail);

            var position = tail.AsSpan().LastIndexOf(Utf16Signature);
            var isUtf16 = position >= 0;
            if (!isUtf16)
            {
                position = tail.AsSpan().LastIndexOf(Utf8Signature);
            }

            if (position < 0)
            {
                return null;
            }

            var length = Math.Min(tail.Length - position, XmlReadLimitBytes);
            if (isUtf16 && (length & 1) == 1)
            {
                length--;
            }

            var encoding = isUtf16 ? System.Text.Encoding.Unicode : System.Text.Encoding.UTF8;
            var text = encoding.GetString(tail, position, length);
            var end = text.LastIndexOf("</WIM>", StringComparison.Ordinal);
            if (end >= 0)
            {
                text = text[..(end + "</WIM>".Length)];
            }

            text = text.TrimEnd('\0').TrimStart('\uFEFF').Trim();
            return text.Length == 0 ? null : Parse(text);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static ImageOsInfo? Parse(string text)
    {
        System.Xml.Linq.XDocument document;
        try
        {
            document = System.Xml.Linq.XDocument.Parse(text);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }

        var images = document.Root?.Elements("IMAGE").ToList() ?? [];
        var image = images.FirstOrDefault();
        var windows = image?.Element("WINDOWS");
        // 真实镜像（DISM/WIMBoot 封盘）把版本号嵌在 <WINDOWS><VERSION> 下；直接子元素仅作兼容回退。
        var version = windows?.Element("VERSION") ?? windows;
        if (version is null || !TryParseInt(version.Element("MAJOR"), out var major)
            || !TryParseInt(version.Element("MINOR"), out var minor))
        {
            return null;
        }

        // BUILD 缺失时视为 0（仍可给出主次版本判断）。
        _ = TryParseInt(version.Element("BUILD"), out var build);
        var displayName = image!.Element("DISPLAYNAME")?.Value ?? image.Element("NAME")?.Value;
        var isServer = images.Any(IsServerImageElement);
        return new ImageOsInfo(
            major,
            minor,
            build,
            string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            isServer);
    }

    private static bool IsServerImageElement(System.Xml.Linq.XElement image)
    {
        var windows = image.Element("WINDOWS");
        var edition = windows?.Element("EDITIONID")?.Value;
        var installationType = windows?.Element("INSTALLATIONTYPE")?.Value;
        if (string.Equals(installationType, "Server", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var name = image.Element("DISPLAYNAME")?.Value ?? image.Element("NAME")?.Value;
        return ServerImageDetector.IsServerName(name, edition);
    }

    private static bool TryParseInt(System.Xml.Linq.XElement? element, out int value)
        => int.TryParse(element?.Value, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);

    private static bool HasWimMagic(ReadOnlySpan<byte> magic)
        => (magic[0] == 'M' && magic[1] == 'S' && magic[2] == 'W' && magic[3] == 'I' && magic[4] == 'M')
        || (magic[0] == 'W' && magic[1] == 'L' && magic[2] == 'P' && magic[3] == 'W' && magic[4] == 'M');
}

/// <summary>Windows 2000 / XP / Server 2003 一类旧版安装介质探测（I386 / AMD64 / IA64 布局，无 install.wim）。</summary>
public static class LegacySetupDetector
{
    /// <summary>判断挂载根是否为 XP 时代旧版安装介质。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    /// <returns>旧版介质描述；非旧版介质返回 null。</returns>
    public static string? TryDescribe(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            if (File.Exists(Path.Combine(root, "I386", "TXTSETUP.SIF")))
            {
                return "Windows 2000 / XP / Server 2003 旧版安装介质（I386 布局）";
            }

            // Windows XP Professional x64 Edition 的安装源在 AMD64 目录（根目录的 I386 只是附带组件）。
            if (File.Exists(Path.Combine(root, "AMD64", "TXTSETUP.SIF")))
            {
                return "Windows XP Professional x64 Edition / Server 2003 x64 旧版安装介质（AMD64 布局）";
            }

            if (File.Exists(Path.Combine(root, "IA64", "TXTSETUP.SIF")))
            {
                return "Windows 旧版安装介质（IA64 布局）";
            }

            if (Directory.EnumerateFiles(root, "WIN51*", SearchOption.TopDirectoryOnly).Any())
            {
                return "Windows 2000 / XP / Server 2003 旧版安装介质（WIN51 标记）";
            }

            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
