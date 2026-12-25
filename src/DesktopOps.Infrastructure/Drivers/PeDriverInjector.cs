using System.Globalization;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>PE 启动镜像驱动注入结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="WimPath">目标 WIM。</param>
/// <param name="DriverDirectory">注入的驱动目录。</param>
/// <param name="Message">说明或错误。</param>
public sealed record PeDriverInjectResult(bool Succeeded, string WimPath, string DriverDirectory, string Message);

/// <summary>PE WIM 索引选择规则（显式索引优先，其次名称/描述包含关键词）。</summary>
public sealed record PeWimIndexSelection(IReadOnlyList<string> NameContains, int? ExplicitIndex)
{
    public static PeWimIndexSelection Default { get; } = new(["11PEX64", "Windows PE", "WinPE"], null);
}

/// <summary>PE WIM 索引解析结果（失败时不回落到索引 1）。</summary>
public sealed record PeWimIndexResolution(bool Succeeded, int? Index, string Message);

/// <summary>将存储/阵列驱动离线注入 PE 启动镜像（DISM 挂载 → /Add-Driver /Recurse → 提交）。</summary>
public sealed class PeDriverInjector
{
    private static readonly TimeSpan MountTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AddDriverTimeout = TimeSpan.FromMinutes(15);
    private readonly IProcessRunner _runner;

    /// <summary>通过 DISM /Get-WimInfo 解析 PE WIM 索引；解析失败或无匹配明确失败，绝不静默回落到 1。</summary>
    public async Task<PeWimIndexResolution> ResolveWimIndexAsync(
        string wimPath,
        PeWimIndexSelection selection,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(wimPath) || !File.Exists(wimPath))
        {
            return new PeWimIndexResolution(false, null, "PE 启动镜像不存在：" + (wimPath ?? "(null)"));
        }

        var result = await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = "dism.exe",
                Arguments = ["/English", "/Get-WimInfo", "/WimFile:" + Path.GetFullPath(wimPath)],
                Timeout = TimeSpan.FromMinutes(2)
            },
            cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return new PeWimIndexResolution(false, null, "DISM Get-WimInfo 失败（退出码 " + result.ExitCode + "）：" + Tail(result.StandardError));
        }

        return SelectWimIndex(result.StandardOutput, selection);
    }

    /// <summary>纯函数解析 DISM Get-WimInfo 文本并选择索引（供单元测试）。</summary>
    public static PeWimIndexResolution SelectWimIndex(string dismOutput, PeWimIndexSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        IReadOnlyList<DesktopOps.Infrastructure.Dism.WimImageInfo> images;
        try
        {
            images = DesktopOps.Infrastructure.Dism.WimInfoParser.Parse(dismOutput);
        }
        catch (FormatException exception)
        {
            return new PeWimIndexResolution(false, null, "无法解析 DISM Get-WimInfo 输出：" + exception.Message);
        }

        if (selection.ExplicitIndex is { } explicitIndex)
        {
            if (explicitIndex < 1 || images.All(i => i.Index != explicitIndex))
            {
                return new PeWimIndexResolution(false, null, "指定的 WIM 索引不存在：" + explicitIndex);
            }

            return new PeWimIndexResolution(true, explicitIndex, "使用显式配置的 WIM 索引 " + explicitIndex + "。");
        }

        foreach (var image in images.OrderBy(i => i.Index))
        {
            var hit = selection.NameContains.Any(keyword =>
                !string.IsNullOrWhiteSpace(keyword)
                && ((image.Name?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (image.Description?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)));
            if (hit)
            {
                return new PeWimIndexResolution(true, image.Index, "按名称匹配到 WIM 索引 " + image.Index + "（" + image.Name + "）。");
            }
        }

        return new PeWimIndexResolution(false, null, "WIM 内未找到匹配名称规则（" + string.Join("/", selection.NameContains) + "）的镜像。");
    }

    /// <summary>创建注入器。</summary>
    /// <param name="runner">进程执行器。</param>
    public PeDriverInjector(IProcessRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
    }

    /// <summary>把驱动目录注入 WIM 指定索引。</summary>
    /// <param name="wimPath">PE 启动 WIM 路径。</param>
    /// <param name="wimIndex">映像索引。</param>
    /// <param name="driverDirectory">含 .inf 的驱动目录。</param>
    /// <param name="mountDirectory">挂载目录（不得已存在非空内容）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>注入结果。</returns>
    public async Task<PeDriverInjectResult> InjectAsync(
        string wimPath,
        int wimIndex,
        string driverDirectory,
        string mountDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wimPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(driverDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        if (wimIndex < 1)
        {
            return new PeDriverInjectResult(false, wimPath, driverDirectory, "WIM 索引必须大于等于 1。");
        }

        if (!File.Exists(wimPath))
        {
            return new PeDriverInjectResult(false, wimPath, driverDirectory, "PE 启动镜像不存在：" + wimPath);
        }

        if (!Directory.Exists(driverDirectory))
        {
            return new PeDriverInjectResult(false, wimPath, driverDirectory, "驱动目录不存在：" + driverDirectory);
        }

        var mount = Path.GetFullPath(mountDirectory);
        Directory.CreateDirectory(mount);
        var mountResult = await RunAsync(
            ["/English", "/Mount-Image", "/ImageFile:" + wimPath, "/Index:" + wimIndex.ToString(CultureInfo.InvariantCulture), "/MountDir:" + mount],
            MountTimeout,
            cancellationToken).ConfigureAwait(false);
        if (!mountResult.Succeeded)
        {
            return new PeDriverInjectResult(false, wimPath, driverDirectory, "挂载 PE 启动镜像失败：" + Tail(mountResult.StandardError));
        }

        try
        {
            var addResult = await RunAsync(
                ["/English", "/Image:" + mount, "/Add-Driver", "/Driver:" + Path.GetFullPath(driverDirectory), "/Recurse"],
                AddDriverTimeout,
                cancellationToken).ConfigureAwait(false);
            if (!addResult.Succeeded)
            {
                await DiscardAsync(mount, cancellationToken).ConfigureAwait(false);
                return new PeDriverInjectResult(false, wimPath, driverDirectory, "向 PE 启动镜像注入驱动失败：" + Tail(addResult.StandardError));
            }

            var commit = await RunAsync(
                ["/English", "/Unmount-Image", "/MountDir:" + mount, "/Commit"],
                MountTimeout,
                cancellationToken).ConfigureAwait(false);
            if (!commit.Succeeded)
            {
                await DiscardAsync(mount, cancellationToken).ConfigureAwait(false);
                return new PeDriverInjectResult(false, wimPath, driverDirectory, "提交 PE 启动镜像失败：" + Tail(commit.StandardError));
            }

            return new PeDriverInjectResult(true, wimPath, driverDirectory, "已把阵列驱动注入 PE 启动镜像。");
        }
        catch (OperationCanceledException)
        {
            await DiscardAsync(mount, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        => await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = "dism.exe",
                Arguments = arguments,
                Timeout = timeout
            },
            cancellationToken).ConfigureAwait(false);

    private async Task DiscardAsync(string mountDirectory, CancellationToken cancellationToken)
    {
        try
        {
            await RunAsync(
                ["/English", "/Unmount-Image", "/MountDir:" + mountDirectory, "/Discard"],
                MountTimeout,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
        }
    }

    private static string Tail(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= 240 ? trimmed : trimmed[^240..];
    }
}
