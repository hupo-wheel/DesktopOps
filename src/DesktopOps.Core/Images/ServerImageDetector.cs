namespace DesktopOps.Core.Images;

/// <summary>
/// Windows Server 安装镜像识别与“数据中心版（含桌面体验）”版本自动选择规则。
/// 识别依据：索引名称/描述中的 “Windows Server”“Server Core”“服务器”，或版本类别（Edition）以 “Server” 开头。
/// </summary>
public static class ServerImageDetector
{
    private static readonly string[] ServerNameKeywords = ["Windows Server", "Server Core", "服务器"];

    private static readonly string[] DatacenterKeywords = ["Datacenter", "数据中心"];

    private static readonly string[] DesktopExperienceKeywords = ["Desktop Experience", "桌面体验"];

    private static readonly string[] CoreKeywords = ["Server Core", "Core Installation"];

    /// <summary>判断某个名称/版本类别是否属于 Windows Server 镜像。</summary>
    /// <param name="name">索引名称或显示名（如 “Windows Server 2022 Datacenter (Desktop Experience)”）。</param>
    /// <param name="editionId">版本类别（如 “ServerDatacenter”）。</param>
    /// <returns>是否为服务器镜像。</returns>
    public static bool IsServerName(string? name, string? editionId = null)
    {
        if (!string.IsNullOrWhiteSpace(editionId)
            && editionId.Trim().StartsWith("Server", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return ServerNameKeywords.Any(keyword =>
            name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>判断单个索引是否属于 Windows Server。</summary>
    /// <param name="index">镜像索引。</param>
    /// <returns>是否为服务器索引。</returns>
    public static bool IsServerIndex(ImageIndexInfo index)
    {
        ArgumentNullException.ThrowIfNull(index);
        return IsServerName(index.Name, index.Edition) || IsServerName(index.Description);
    }

    /// <summary>索引列表中是否包含 Windows Server 镜像。</summary>
    /// <param name="indexes">索引列表。</param>
    /// <returns>是否包含服务器镜像。</returns>
    public static bool ContainsServerImage(IEnumerable<ImageIndexInfo> indexes)
        => indexes.Any(IsServerIndex);

    /// <summary>选择“数据中心版（含桌面体验）”索引；未找到时返回 null。</summary>
    /// <param name="indexes">索引列表。</param>
    /// <returns>首选索引；无数据中心版时返回 null。</returns>
    public static ImageIndexInfo? SelectDatacenterDesktop(IEnumerable<ImageIndexInfo> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        var datacenter = indexes
            .Where(index => IsServerIndex(index)
                && DatacenterKeywords.Any(keyword =>
                    index.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (datacenter.Count == 0)
        {
            return null;
        }

        // 优先“含桌面体验”的版本；其次退化为“非 Server Core”版本（2012 R2 时代的 GUI 版本无后缀）。
        var desktop = datacenter.FirstOrDefault(index =>
            DesktopExperienceKeywords.Any(keyword =>
                index.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        if (desktop is not null)
        {
            return desktop;
        }

        var guiDefault = datacenter.FirstOrDefault(index =>
            !CoreKeywords.Any(keyword => index.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        return guiDefault ?? datacenter[0];
    }
}
