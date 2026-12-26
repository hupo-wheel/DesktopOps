using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>离线驱动注入请求（部署段；Windows 7 新平台教程式支持）。</summary>
/// <param name="ImageDir">已应用映像目录（如 W:\）。</param>
/// <param name="DriverDirs">驱动目录（解压到含 .inf 的目录层；DISM /Add-Driver /Recurse）。</param>
/// <param name="DriverPackages">离线补丁包（.msu/.cab，如 KB2990941/KB3087873）。</param>
/// <param name="Win7Detected">介质为 Windows 7（未提供驱动时给出教程式提示）。</param>
public sealed record DriverInjectionRequest(
    string ImageDir,
    IReadOnlyList<string> DriverDirs,
    IReadOnlyList<string> DriverPackages,
    bool Win7Detected = false);

/// <summary>
/// 离线驱动/补丁注入执行器：按装机教程的通用做法，在映像释放后、首次启动前把
/// USB 3.0（xHCI）/ NVMe / AHCI 驱动与 NVMe 补丁注入目标系统，避免新平台首次启动蓝屏或键鼠失灵。
/// </summary>
public static class DriverInjectionExecutor
{
    /// <summary>驱动注入步骤编号。</summary>
    public const string DriversStepId = "D09b.drivers";

    /// <summary>补丁安装步骤编号。</summary>
    public const string PackagesStepId = "D09c.packages";

    private const string DriversTitle = "离线注入驱动（USB 3.0 / NVMe / AHCI）";
    private const string PackagesTitle = "离线安装补丁包（NVMe：KB2990941/KB3087873）";

    /// <summary>构造 DISM /Add-Driver 参数。</summary>
    /// <param name="imageDir">已应用映像目录。</param>
    /// <param name="driverDir">驱动目录（含 .inf 的目录层）。</param>
    /// <returns>参数列表。</returns>
    public static IReadOnlyList<string> BuildDriverArguments(string imageDir, string driverDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(driverDir);
        return ["/Image:" + imageDir, "/Add-Driver", "/Driver:" + driverDir, "/Recurse"];
    }

    /// <summary>构造 DISM /Add-Package 参数。</summary>
    /// <param name="imageDir">已应用映像目录。</param>
    /// <param name="packagePath">补丁包路径（.msu/.cab）。</param>
    /// <returns>参数列表。</returns>
    public static IReadOnlyList<string> BuildPackageArguments(string imageDir, string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        return ["/Image:" + imageDir, "/Add-Package", "/PackagePath:" + packagePath];
    }

    /// <summary>注入驱动目录（dry-run 渲染；未提供目录为跳过，不阻断）。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="request">请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static async Task<StageStepResult> RunDriversAsync(
        IProcessRunner runner,
        DriverInjectionRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        var dirs = request.DriverDirs ?? [];
        if (dirs.Count == 0)
        {
            return new StageStepResult(
                DriversStepId,
                DriversTitle,
                "（跳过）",
                StageStepOutcome.Skipped,
                null,
                request.Win7Detected
                    ? "跳过-未提供驱动目录：检测到 Windows 7 映像；新平台首次启动可能蓝屏（如 0x0000007B）或键鼠失灵。教程做法：把主板 USB 3.0（xHCI）、NVMe、AHCI 驱动解压到含 .inf 的目录层，用 --driver-dirs 指向后重试。"
                    : "跳过-未提供驱动目录：Windows 7 / 8.x 装到新平台时建议注入 USB 3.0 / NVMe / AHCI 驱动（教程做法，--driver-dirs）。");
        }

        var skippedInvalid = new List<string>();
        if (!options.DryRun)
        {
            var valid = new List<string>();
            foreach (var dir in dirs)
            {
                if (HasInfDirectory(dir))
                {
                    valid.Add(dir);
                }
                else
                {
                    skippedInvalid.Add(dir);
                }
            }

            if (valid.Count == 0)
            {
                return new StageStepResult(
                    DriversStepId,
                    DriversTitle,
                    "（跳过）",
                    StageStepOutcome.Skipped,
                    null,
                    "驱动目录二次校验未通过（不存在或不含 .inf），已全部跳过：" + string.Join("；", skippedInvalid));
            }

            dirs = valid;
        }

        var step = await RunManyAsync(
            runner,
            options,
            DriversStepId,
            DriversTitle,
            "注入",
            dirs,
            driverDir => BuildDriverArguments(request.ImageDir, driverDir),
            item => "驱动目录 " + item,
            cancellationToken).ConfigureAwait(false);

        if (skippedInvalid.Count > 0)
        {
            step = step with
            {
                Message = (step.Message ?? string.Empty) + "（已二次校验剔除无效驱动目录：" + string.Join("；", skippedInvalid) + "）"
            };
        }

        return step;
    }

    private static bool HasInfDirectory(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                && Directory.EnumerateFiles(directory, "*.inf", SearchOption.AllDirectories).Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>安装离线补丁包（dry-run 渲染；未提供补丁为跳过，不阻断）。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="request">请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static Task<StageStepResult> RunPackagesAsync(
        IProcessRunner runner,
        DriverInjectionRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        var packages = request.DriverPackages ?? [];
        if (packages.Count == 0)
        {
            return Task.FromResult(new StageStepResult(
                PackagesStepId,
                PackagesTitle,
                "（跳过）",
                StageStepOutcome.Skipped,
                null,
                request.Win7Detected
                    ? "跳过-未提供补丁包：目标盘为 NVMe 时 Windows 7 需要 KB2990941 与 KB3087873（.msu/.cab，--driver-packages）；SATA 目标可忽略。"
                    : "跳过-未提供补丁包：如目标盘为 NVMe，Windows 7 需 KB2990941/KB3087873 才能识别该硬盘。"));
        }

        return RunManyAsync(
            runner,
            options,
            PackagesStepId,
            PackagesTitle,
            "安装",
            request.DriverPackages ?? [],
            packagePath => BuildPackageArguments(request.ImageDir, packagePath),
            item => "补丁包 " + item,
            cancellationToken);
    }

    private static async Task<StageStepResult> RunManyAsync(
        IProcessRunner runner,
        StageExecutionOptions options,
        string stepId,
        string title,
        string verb,
        IReadOnlyList<string> items,
        Func<string, IReadOnlyList<string>> buildArguments,
        Func<string, string> describe,
        CancellationToken cancellationToken)
    {
        var commandLines = items
            .Select(item => StageRunner.CommandLine("dism.exe", buildArguments(item)))
            .ToList();
        var auditText = string.Join("；", commandLines);

        if (options.DryRun)
        {
            return new StageStepResult(
                stepId,
                title,
                auditText,
                StageStepOutcome.Planned,
                null,
                "dry-run：将依次对 " + items.Count + " 项执行 DISM 离线维护（/Image 指向已应用映像）。",
                string.Join(Environment.NewLine, commandLines));
        }

        var executed = 0;
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var result = await runner.RunAsync(
                new ProcessRequest
                {
                    FileName = "dism.exe",
                    Arguments = buildArguments(item),
                    Timeout = TimeSpan.FromMinutes(30),
                    StandardOutputReceived = ApplyImageExecutor.CreateDismObserver(
                        options,
                        stepId,
                        index * 100.0 / items.Count,
                        100.0 / items.Count)
                },
                cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return new StageStepResult(
                    stepId,
                    title,
                    auditText,
                    StageStepOutcome.Failed,
                    result.ExitCode,
                    describe(item) + " " + verb + "失败：" + StageRunner.FailureMessage(result),
                    string.Join(Environment.NewLine, commandLines));
            }

            executed++;
        }

        return new StageStepResult(
            stepId,
            title,
            auditText,
            StageStepOutcome.Executed,
            0,
            "已对 " + executed.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 项完成离线" + verb + "。",
            string.Join(Environment.NewLine, commandLines));
    }
}
