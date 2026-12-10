using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>bcdboot 请求。</summary>
/// <param name="WindowsDrive">Windows 所在盘符（如 W:）。</param>
/// <param name="EspDrive">ESP 盘符（如 S:；Legacy 模式忽略）。</param>
/// <param name="BootMode">固件模式：UEFI 写 ESP，Legacy 写活动分区（本布局中即 Windows 分区）。</param>
public sealed record BcdBootRequest(
    string WindowsDrive,
    string EspDrive,
    DeployBootMode BootMode = DeployBootMode.Uefi)
{
    /// <summary>Windows 目录（如 W:\Windows）。</summary>
    public string WindowsDirectory => WindowsDrive.TrimEnd('\\') + @"\Windows";

    /// <summary>引导文件写入目标：BIOS/MBR 为活动分区（Windows 分区本身），UEFI 为 ESP。</summary>
    public string BootDrive => BootMode == DeployBootMode.Legacy ? WindowsDrive : EspDrive;

    /// <summary>步骤标题。</summary>
    public string Title => BootMode == DeployBootMode.Legacy
        ? "写入 BIOS/MBR 引导（bcdboot，/s 指向活动分区）"
        : "写入 UEFI 引导（bcdboot，/s 指向 ESP）";
}

/// <summary>bcdboot 执行器：/s 明确指向引导分区（ESP 或活动分区）、固件参数按模式固定、/l zh-cn。</summary>
public static class BcdBootExecutor
{
    /// <summary>步骤编号。</summary>
    public const string StepId = "D10.bcdboot";

    /// <summary>构造参数。</summary>
    /// <param name="request">请求。</param>
    /// <returns>参数列表。</returns>
    public static IReadOnlyList<string> BuildArguments(BcdBootRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.WindowsDrive);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.EspDrive);
        return
        [
            request.WindowsDirectory,
            "/s",
            request.BootDrive,
            "/f",
            request.BootMode == DeployBootMode.Legacy ? "BIOS" : "UEFI",
            "/l",
            "zh-cn"
        ];
    }

    /// <summary>执行（dry-run 只渲染计划）。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="request">请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static Task<StageStepResult> RunAsync(
        IProcessRunner runner,
        BcdBootRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
        => StageRunner.RunAsync(
            runner,
            options,
            StepId,
            request.Title,
            "bcdboot.exe",
            BuildArguments(request),
            TimeSpan.FromMinutes(10),
            null,
            cancellationToken);
}
