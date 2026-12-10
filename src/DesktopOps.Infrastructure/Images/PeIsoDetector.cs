namespace DesktopOps.Infrastructure.Images;

/// <summary>PE 启动盘探测：基于 EasyU/FirPE 等真实布局（卷标、标志文件、BOOT 目录）识别，返回可读的镜像类型。</summary>
public static class PeIsoDetector
{
    private static readonly (string Keyword, string Description)[] LabelKeywords =
    [
        ("easyu", "EasyU 优启通"),
        ("优启通", "EasyU 优启通"),
        ("firpe", "FirPE"),
        ("wepe", "WePE 微 PE"),
        ("winpe", "WinPE 启动盘"),
        ("edgeless", "Edgeless PE"),
        ("usm", "USM PE")
    ];

    private static readonly (string Marker, string Description)[] FileMarkers =
    [
        (@"EASYU.FLG", "EasyU 优启通"),
        (@"sources\boot.wim", "WinPE 启动盘"),
        (@"BOOT\10PEx64.wim", "EasyU 优启通"),
        (@"BOOT\11PEX64.WIM", "FirPE"),
        (@"BOOT\03PE.WIM", "FirPE"),
        (@"VENTOY.DAT", "Ventoy / FirPE"),
        (@"GRLDR", "grub4dos 引导的 PE")
    ];

    private static readonly (string Marker, string Description)[] DirectoryMarkers =
    [
        (@"PETOOLS", "EasyU 优启通"),
        (@"WXPE", "EasyU 优启通")
    ];

    /// <summary>判断挂载根是否为 PE 介质并给出类型描述。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    /// <returns>PE 类型描述；非 PE 介质返回 null。</returns>
    public static string? TryDescribe(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            // 防御性短路：带完整安装映像的介质必然不是 PE（其 sources\boot.wim 不应触发误报）。
            if (File.Exists(Path.Combine(root, "sources", "install.wim"))
                || File.Exists(Path.Combine(root, "sources", "install.esd")))
            {
                return null;
            }

            if (VolumeLabelReader.TryRead(root) is { } label)
            {
                foreach (var (keyword, description) in LabelKeywords)
                {
                    if (label.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        return description + "（卷标：" + label + "）";
                    }
                }
            }

            foreach (var (marker, description) in FileMarkers)
            {
                if (File.Exists(Path.Combine(root, marker)))
                {
                    return description;
                }
            }

            foreach (var (marker, description) in DirectoryMarkers)
            {
                if (Directory.Exists(Path.Combine(root, marker)))
                {
                    return description;
                }
            }

            // 常见 PE 布局：BOOT 目录下直接存放 PE 的 *.wim（Windows 安装盘不会这样放）。
            var bootDirectory = Path.Combine(root, "BOOT");
            if (Directory.Exists(bootDirectory)
                && Directory.EnumerateFiles(bootDirectory, "*.wim").Any())
            {
                return "WinPE 启动盘";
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
