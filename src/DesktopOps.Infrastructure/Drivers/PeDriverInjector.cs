using System.Globalization;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>PE 启动镜像驱动注入结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="WimPath">目标 WIM。</param>
/// <param name="DriverDirectory">注入的驱动目录。</param>
/// <param name="Message">说明或错误。</param>
public sealed record PeDriverInjectResult(bool Succeeded, string WimPath, string DriverDirectory, string Message);

/// <summary>将存储/阵列驱动离线注入 PE 启动镜像（DISM 挂载 → /Add-Driver /Recurse → 提交）。</summary>
public sealed class PeDriverInjector
{
    private static readonly TimeSpan MountTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AddDriverTimeout = TimeSpan.FromMinutes(15);
    private readonly IProcessRunner _runner;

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
