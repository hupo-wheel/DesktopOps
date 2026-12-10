namespace DesktopOps.Infrastructure.Images;

/// <summary>Linux 发行版介质探测：命中常见 Linux 布局时返回可读的发行版线索，用于给出针对性提示。</summary>
public static class LinuxIsoDetector
{
    private static readonly string[] DistributionKeywords =
    [
        "ubuntu", "debian", "fedora", "centos", "rhel", "red hat", "rocky", "alma",
        "kali", "mint", "manjaro", "opensuse", "suse", "linux", "zorin", "elementary"
    ];

    private static readonly (string Marker, string Distribution)[] DirectoryMarkers =
    [
        (@"casper", "Ubuntu / Debian Live"),
        (@"LiveOS", "Fedora / CentOS 系 Live"),
        (@"isolinux", "Linux（isolinux 引导）"),
        (@"boot\isolinux", "Linux（isolinux 引导）"),
        (@"arch", "Arch Linux"),
        (@"live", "Debian / Kali Live")
    ];

    private static readonly (string Marker, string Distribution)[] FileMarkers =
    [
        (@"LiveOS\squashfs.img", "Fedora / CentOS 系 Live"),
        (@"images\install.img", "Fedora / RHEL 系"),
        (@"live\filesystem.squashfs", "Debian / Kali Live"),
        (@"casper\filesystem.squashfs", "Ubuntu Live")
    ];

    /// <summary>检测挂载根是否为 Linux 安装/启动介质。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    /// <returns>发行版线索（卷标或发行版名称）；非 Linux 介质返回 null。</returns>
    public static string? TryDetect(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            if (VolumeLabelReader.TryRead(root) is { } label)
            {
                foreach (var keyword in DistributionKeywords)
                {
                    if (label.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        return label;
                    }
                }
            }

            var infoPath = Path.Combine(root, @".disk\info");
            if (File.Exists(infoPath))
            {
                var firstLine = File.ReadLines(infoPath).FirstOrDefault()?.Trim();
                if (!string.IsNullOrWhiteSpace(firstLine))
                {
                    return firstLine.Length <= 120 ? firstLine : firstLine[..120] + "…";
                }

                return "Ubuntu / Debian Live";
            }

            foreach (var (marker, distribution) in DirectoryMarkers)
            {
                if (Directory.Exists(Path.Combine(root, marker)))
                {
                    return distribution;
                }
            }

            foreach (var (marker, distribution) in FileMarkers)
            {
                if (File.Exists(Path.Combine(root, marker)))
                {
                    return distribution;
                }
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
