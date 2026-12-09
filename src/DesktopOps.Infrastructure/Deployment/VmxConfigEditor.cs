using System.Globalization;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>VMX 配置编辑：仅追加/替换 bios.bootOrder，不触碰其他键。</summary>
public static class VmxConfigEditor
{
    /// <summary>引导顺序键名。</summary>
    public const string BootOrderKey = "bios.bootOrder";

    /// <summary>首选引导顺序：光驱优先，其次硬盘。</summary>
    public const string CdromFirstValue = "cdrom,hdd";

    /// <summary>描述将要写入的变更（dry-run 报告用）。</summary>
    /// <param name="vmxPath">VMX 路径。</param>
    /// <returns>变更描述。</returns>
    public static string DescribeBootOrderChange(string vmxPath)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{vmxPath}：写入 {BootOrderKey} = \"{CdromFirstValue}\"（替换既有同名键）");

    /// <summary>VMX 是否已有 cdrom-image 设备指向目标 ISO（挂载幂等探测）。</summary>
    /// <param name="vmxPath">VMX 路径。</param>
    /// <param name="isoPath">目标 ISO（完整路径）。</param>
    /// <returns>已指向目标 ISO 返回 true。</returns>
    public static bool IsCdromImageMounted(string vmxPath, string isoPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vmxPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        if (!File.Exists(vmxPath))
        {
            throw new FileNotFoundException("VMX 文件不存在。", vmxPath);
        }

        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(vmxPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            entries[line[..separator].Trim()] = line[(separator + 1)..].Trim().Trim('"');
        }

        foreach (var (key, value) in entries)
        {
            if (!key.EndsWith(".fileName", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(value, isoPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var prefix = key[..^".fileName".Length];
            if (entries.TryGetValue(prefix + ".deviceType", out var deviceType)
                && string.Equals(deviceType, "cdrom-image", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>读取当前引导顺序；键不存在时返回 null。</summary>
    /// <param name="vmxPath">VMX 路径。</param>
    /// <returns>bios.bootOrder 当前值。</returns>
    public static string? GetBootOrder(string vmxPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vmxPath);
        if (!File.Exists(vmxPath))
        {
            throw new FileNotFoundException("VMX 文件不存在。", vmxPath);
        }

        foreach (var raw in File.ReadAllLines(vmxPath))
        {
            var line = raw.Trim();
            if (!line.StartsWith(BootOrderKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator < 0)
            {
                return string.Empty;
            }

            return line[(separator + 1)..].Trim().Trim('"');
        }

        return null;
    }

    /// <summary>写入 bios.bootOrder = "cdrom,hdd"；同键先移除再追加，保证唯一。</summary>
    /// <param name="vmxPath">VMX 路径。</param>
    /// <exception cref="FileNotFoundException">VMX 不存在。</exception>
    public static void ApplyCdromFirstBoot(string vmxPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vmxPath);
        if (!File.Exists(vmxPath))
        {
            throw new FileNotFoundException("VMX 文件不存在。", vmxPath);
        }

        var lines = File.ReadAllLines(vmxPath).ToList();
        lines.RemoveAll(line => line.TrimStart().StartsWith(BootOrderKey, StringComparison.OrdinalIgnoreCase));
        lines.Add(BootOrderKey + " = \"" + CdromFirstValue + "\"");
        File.WriteAllLines(vmxPath, lines);
    }
}
