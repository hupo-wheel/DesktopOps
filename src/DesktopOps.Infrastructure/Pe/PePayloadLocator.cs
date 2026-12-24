namespace DesktopOps.Infrastructure.Pe;

public sealed record PePayloadResolution(string? Directory, string? Error, bool IsBundled);

public static class PePayloadLocator
{
    public const string CliFileName = "DesktopOps.Cli.exe";
    public const string BundledDirectoryName = "payload";

    public static PePayloadResolution Resolve(string? customDirectory, string baseDirectory, bool requirePayload)
    {
        if (!string.IsNullOrWhiteSpace(customDirectory))
        {
            var custom = customDirectory.Trim();
            if (!Directory.Exists(custom) || !File.Exists(Path.Combine(custom, CliFileName)))
            {
                return new PePayloadResolution(
                    null,
                    $"载荷目录不可用：{custom}（需为包含 {CliFileName} 的目录）。",
                    IsBundled: false);
            }

            return new PePayloadResolution(custom, null, IsBundled: false);
        }

        var bundled = Path.Combine(baseDirectory, BundledDirectoryName);
        if (File.Exists(Path.Combine(bundled, CliFileName)))
        {
            return new PePayloadResolution(bundled, null, IsBundled: true);
        }

        if (File.Exists(Path.Combine(baseDirectory, CliFileName)))
        {
            return new PePayloadResolution(baseDirectory, null, IsBundled: true);
        }

        if (requirePayload)
        {
            return new PePayloadResolution(
                null,
                $"未找到内置 PE 安装载荷（{BundledDirectoryName}\\{CliFileName}）。请使用完整发布包，或在高级设置中填写包含 {CliFileName} 的载荷目录。",
                IsBundled: false);
        }

        return new PePayloadResolution(null, null, IsBundled: false);
    }
}
