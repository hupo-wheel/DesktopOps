using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Pe.Bcd;

namespace DesktopOps.Infrastructure.Pe;

/// <summary>一次性 PE 引导编排：暂存校验 → 计划落盘 → BCD 写入 → 逐项 verify → 状态存档；卸载按归属清理。</summary>
public sealed class PeBootOrchestrator
{
    /// <summary>默认条目描述（ASCII，便于描述反查）。</summary>
    public const string DefaultDescription = "DesktopOps PE";

    /// <summary>默认暂存目录（系统盘）。</summary>
    public const string DefaultStagingDirectory = @"C:\DesktopOpsPE";

    private const string RamdiskOptions = "{ramdiskoptions}";
    private const string BootManager = "{bootmgr}";
    private const string EfiLoaderPath = @"\windows\system32\boot\winload.efi";
    private const string BiosLoaderPath = @"\windows\system32\winload.exe";
    private const string SdiFileName = "BOOT.SDI";
    private const long Mib = 1024L * 1024;

    private readonly IBcdService _bcd;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建编排器。</summary>
    /// <param name="bcd">BCD 服务。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public PeBootOrchestrator(IBcdService bcd, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(bcd);
        _bcd = bcd;
        _logger = logger;
    }

    /// <summary>注册一次性 PE 引导。</summary>
    /// <param name="request">注册请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果。</returns>
    public async Task<PeBootOutcome> RegisterAsync(
        PeBootRegisterRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var wimSource = Path.GetFullPath(request.WimPath);
        if (!File.Exists(wimSource))
        {
            return Fail("WIM 文件不存在：" + wimSource);
        }

        var sdiSource = string.IsNullOrWhiteSpace(request.SdiPath)
            ? Path.Combine(Path.GetDirectoryName(wimSource)!, SdiFileName)
            : Path.GetFullPath(request.SdiPath);
        if (!File.Exists(sdiSource))
        {
            return Fail("BOOT.SDI 不存在：" + sdiSource);
        }

        var description = string.IsNullOrWhiteSpace(request.Description)
            ? DefaultDescription
            : request.Description.Trim();

        var systemRoot = GetSystemRoot();
        var staging = Path.GetFullPath(request.StagingDirectory);
        var stagingRoot = Path.GetPathRoot(staging);
        if (string.IsNullOrEmpty(stagingRoot)
            || !string.Equals(stagingRoot, systemRoot, StringComparison.OrdinalIgnoreCase))
        {
            return Fail($"暂存目录必须在系统盘（{systemRoot}）上：{staging}");
        }

        if (string.Equals(staging.TrimEnd('\\'), systemRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return Fail("暂存目录不能是系统盘根目录。");
        }

        var wimBytes = new FileInfo(wimSource).Length;
        var sdiBytes = new FileInfo(sdiSource).Length;
        var requiredBytes = wimBytes + sdiBytes + 256 * Mib;
        var available = new DriveInfo(systemRoot).AvailableFreeSpace;
        if (available < requiredBytes)
        {
            return Fail(
                $"系统盘空间不足：需要 {requiredBytes / Mib} MiB（WIM+SDI+256 MiB 余量），可用 {available / Mib} MiB。");
        }

        var wimSha256 = await HashFileAsync(wimSource, cancellationToken).ConfigureAwait(false);
        var sdiSha256 = await HashFileAsync(sdiSource, cancellationToken).ConfigureAwait(false);

        var wimName = Path.GetFileName(wimSource);
        var wimTarget = Path.Combine(staging, wimName);
        var sdiTarget = Path.Combine(staging, SdiFileName);

        var relativeStaging = staging[systemRoot.Length..]
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Replace('/', '\\');
        var ramdiskDirectoryValue = "\\" + relativeStaging;
        var sdiPathValue = ramdiskDirectoryValue + "\\" + SdiFileName;
        var wimPathValue = ramdiskDirectoryValue + "\\" + wimName;
        var ramdiskDeviceValue = $"ramdisk=[{systemRoot[..2]}]{wimPathValue},{{ramdiskoptions}}";

        var current = await _bcd.TryEnumObjectAsync("{current}", cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return Fail("无法枚举 {current} 引导条目，不能判定固件类型。");
        }

        var loaderPath = BcdOutputParser.IsEfiLoaderPath(current.GetValue("path"))
            ? EfiLoaderPath
            : BiosLoaderPath;

        var enumAll = await _bcd.EnumAllRawAsync(cancellationToken).ConfigureAwait(false);
        var bootManager = await _bcd.TryEnumObjectAsync(BootManager, cancellationToken).ConfigureAwait(false);
        var pendingSequence = bootManager?.GetValue("bootsequence");
        var existingLoaderGuid = BcdOutputParser.TryExtractGuidByDescription(enumAll, description);
        var ramdiskOptions = await _bcd.TryEnumObjectAsync(RamdiskOptions, cancellationToken).ConfigureAwait(false);

        var stagingReady = File.Exists(wimTarget) && File.Exists(sdiTarget)
            && new FileInfo(wimTarget).Length == wimBytes
            && new FileInfo(sdiTarget).Length == sdiBytes;
        if (stagingReady)
        {
            var wimTargetHash = await HashFileAsync(wimTarget, cancellationToken).ConfigureAwait(false);
            var sdiTargetHash = await HashFileAsync(sdiTarget, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(wimTargetHash, wimSha256, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(sdiTargetHash, sdiSha256, StringComparison.OrdinalIgnoreCase))
            {
                if (!request.Force)
                {
                    return Fail($"暂存文件已存在且内容与源不一致：{staging}（确认后用 --force 覆盖）。");
                }

                stagingReady = false;
            }
        }

        if (pendingSequence is not null
            && !string.Equals(pendingSequence, existingLoaderGuid, StringComparison.OrdinalIgnoreCase)
            && !request.Force)
        {
            return Fail(
                $"{BootManager} 已有待执行的一次性引导 {pendingSequence}，为避免覆盖请先完成或清理（--force 覆盖）。");
        }

        if (ramdiskOptions is not null)
        {
            var existingSdiPath = ramdiskOptions.GetValue("ramdisksdipath");
            if (!string.IsNullOrEmpty(existingSdiPath)
                && !string.Equals(existingSdiPath, sdiPathValue, StringComparison.OrdinalIgnoreCase)
                && !request.Force)
            {
                return Fail(
                    $"{RamdiskOptions} 已存在且 ramdisksdipath 指向 {existingSdiPath}（本次需要 {sdiPathValue}），--force 覆盖。");
            }
        }

        var preState = new PeBootPreState(
            ramdiskOptions is not null,
            pendingSequence,
            existingLoaderGuid is not null,
            existingLoaderGuid,
            stagingReady);

        var actions = new List<PeBootActionRecord>
        {
            new("copy-wim", wimTarget, $"源 {wimSource}（{wimBytes / Mib} MiB，SHA256 {wimSha256[..12]}…）"),
            new("copy-sdi", sdiTarget, $"源 {sdiSource}（{sdiBytes / Mib} MiB，SHA256 {sdiSha256[..12]}…）"),
            ramdiskOptions is null
                ? new("create-ramdiskoptions", RamdiskOptions, $"description=DesktopOps PE RAM disk options")
                : new("reuse-ramdiskoptions", RamdiskOptions, "已存在，仅更新 ramdisksdidevice/ramdisksdipath"),
            new("set-element", $"{RamdiskOptions} ramdisksdidevice", "partition=" + systemRoot.TrimEnd('\\')),
            new("set-element", $"{RamdiskOptions} ramdisksdipath", sdiPathValue),
            existingLoaderGuid is null
                ? new("copy-current-entry", "{current}", "生成新加载器条目，description=" + description)
                : new("reuse-loader-entry", existingLoaderGuid, "复用同描述条目，重设全部引导元素"),
            new("set-element", "loader device/osdevice", ramdiskDeviceValue),
            new("set-element", "loader path", loaderPath),
            new("set-element", "loader winpe/detecthal/systemroot", "Yes / Yes / \\windows"),
            new("delete-value", "loader recoverysequence/displaymessageoverride", "剥离恢复序列与提示覆盖"),
            new("set-element", "loader recoveryenabled", "No"),
            new("verify-entry", existingLoaderGuid ?? "（新条目）", "枚举校验 device/path/winpe"),
            new("set-element", $"{BootManager} bootsequence", existingLoaderGuid ?? "（新条目 GUID）"),
            new("verify-bootsequence", BootManager, "枚举校验 bootsequence 指向本条目"),
            new("save-state", request.ArtifactDirectory, "写入 state.json 供卸载判定归属"),
        };

        var planId = string.Create(
            CultureInfo.InvariantCulture,
            $"pe-boot-register-{DateTime.Now:yyyyMMdd-HHmmss}");
        var plan = new PeBootPlan
        {
            PlanId = planId,
            Operation = "register",
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            Description = description,
            StagingDirectory = staging,
            Apply = request.Apply,
            Actions = actions,
            PreState = preState,
            WimTargetPath = wimTarget,
            SdiTargetPath = sdiTarget,
            SourceWimPath = wimSource,
            SourceSdiPath = sdiSource,
            WimBytes = wimBytes,
            WimSha256 = wimSha256,
            SdiBytes = sdiBytes,
            SdiSha256 = sdiSha256,
            LoaderPath = loaderPath,
            RamdiskDeviceValue = ramdiskDeviceValue,
            RamdiskSdiPathValue = sdiPathValue,
        };

        var planFile = PeBootArtifactStore.SavePlan(request.ArtifactDirectory, plan);
        await LogAsync("pe.boot.register.plan-saved", planId, planFile).ConfigureAwait(false);

        if (!request.Apply)
        {
            return new PeBootOutcome(plan, planFile, null, null, []);
        }

        var steps = new List<string>();
        var createdRamdiskOptions = false;
        string? createdLoaderGuid = null;
        var sequenceSet = false;

        try
        {
            Directory.CreateDirectory(staging);
            CopyClearingReadOnly(wimSource, wimTarget);
            CopyClearingReadOnly(sdiSource, sdiTarget);
            steps.Add($"暂存 WIM：{wimTarget}（{wimBytes / Mib} MiB）");
            steps.Add($"暂存 SDI：{sdiTarget}（{sdiBytes / Mib} MiB）");

            var stagedWimHash = await HashFileAsync(wimTarget, cancellationToken).ConfigureAwait(false);
            var stagedSdiHash = await HashFileAsync(sdiTarget, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(stagedWimHash, wimSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("暂存 WIM 哈希校验失败：" + wimTarget);
            }

            if (!string.Equals(stagedSdiHash, sdiSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("暂存 BOOT.SDI 哈希校验失败：" + sdiTarget);
            }

            steps.Add("暂存文件哈希校验通过");

            if (ramdiskOptions is null)
            {
                await _bcd.CreateObjectAsync(RamdiskOptions, "DesktopOps PE RAM disk options", cancellationToken)
                    .ConfigureAwait(false);
                createdRamdiskOptions = true;
                steps.Add("创建 " + RamdiskOptions);
            }

            await _bcd.SetElementAsync(
                RamdiskOptions, "ramdisksdidevice", "partition=" + systemRoot.TrimEnd('\\'), cancellationToken)
                .ConfigureAwait(false);
            await _bcd.SetElementAsync(RamdiskOptions, "ramdisksdipath", sdiPathValue, cancellationToken)
                .ConfigureAwait(false);
            steps.Add($"{RamdiskOptions}：ramdisksdidevice=partition={systemRoot.TrimEnd('\\')}，ramdisksdipath={sdiPathValue}");

            var loaderGuid = existingLoaderGuid
                ?? await _bcd.CopyCurrentEntryAsync(description, cancellationToken).ConfigureAwait(false);
            if (existingLoaderGuid is null)
            {
                createdLoaderGuid = loaderGuid;
                steps.Add($"复制 {BootManager} 生成加载器条目 {loaderGuid}（description={description}）");
            }
            else
            {
                steps.Add($"复用加载器条目 {loaderGuid}");
            }

            await _bcd.SetElementAsync(loaderGuid, "device", ramdiskDeviceValue, cancellationToken)
                .ConfigureAwait(false);
            await _bcd.SetElementAsync(loaderGuid, "osdevice", ramdiskDeviceValue, cancellationToken)
                .ConfigureAwait(false);
            await _bcd.SetElementAsync(loaderGuid, "path", loaderPath, cancellationToken).ConfigureAwait(false);
            await _bcd.SetElementAsync(loaderGuid, "winpe", "Yes", cancellationToken).ConfigureAwait(false);
            await _bcd.SetElementAsync(loaderGuid, "detecthal", "Yes", cancellationToken).ConfigureAwait(false);
            await _bcd.SetElementAsync(loaderGuid, "systemroot", @"\windows", cancellationToken)
                .ConfigureAwait(false);
            steps.Add($"加载器元素：device/osdevice={ramdiskDeviceValue}，path={loaderPath}，winpe=Yes");

            await _bcd.TryDeleteElementAsync(loaderGuid, "recoverysequence", cancellationToken)
                .ConfigureAwait(false);
            await _bcd.TryDeleteElementAsync(loaderGuid, "displaymessageoverride", cancellationToken)
                .ConfigureAwait(false);
            await _bcd.SetElementAsync(loaderGuid, "recoveryenabled", "No", cancellationToken)
                .ConfigureAwait(false);
            steps.Add("剥离 recoverysequence/displaymessageoverride，recoveryenabled=No");

            var loaderSnapshot = await _bcd.TryEnumObjectAsync(loaderGuid, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("加载器条目写入后不可见：" + loaderGuid);
            if (!string.Equals(loaderSnapshot.GetValue("device"), ramdiskDeviceValue, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"加载器 device 校验失败：{loaderSnapshot.GetValue("device")}");
            }

            if (!string.Equals(loaderSnapshot.GetValue("path"), loaderPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"加载器 path 校验失败：{loaderSnapshot.GetValue("path")}");
            }

            if (!string.Equals(loaderSnapshot.GetValue("winpe"), "Yes", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"加载器 winpe 校验失败：{loaderSnapshot.GetValue("winpe")}");
            }

            steps.Add("加载器条目 verify 通过（device/path/winpe）");

            await _bcd.SetBootSequenceAsync(loaderGuid, cancellationToken).ConfigureAwait(false);
            sequenceSet = true;
            var bootManagerAfter = await _bcd.TryEnumObjectAsync(BootManager, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(bootManagerAfter?.GetValue("bootsequence"), loaderGuid, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"bootsequence 校验失败：{bootManagerAfter?.GetValue("bootsequence")}");
            }

            steps.Add($"{BootManager} bootsequence 已设置并 verify 通过：{loaderGuid}");

            PeBootArtifactStore.SaveState(
                request.ArtifactDirectory,
                new PeBootStateRecord
                {
                    LoaderGuid = loaderGuid,
                    Description = description,
                    RamdiskOptionsCreatedByUs = createdRamdiskOptions,
                    StagingDirectory = staging,
                    RegisteredAtUtc = DateTimeOffset.UtcNow
                });
            steps.Add("state.json 已写入");

            var report = new PeBootReport
            {
                PlanId = planId,
                Operation = "register",
                CompletedAtUtc = DateTimeOffset.UtcNow,
                Summary = $"一次性 PE 引导已注册：{loaderGuid}（下次启动进入 PE 后自动失效）。请优雅关机后启动，避免硬重置丢失 BCD 事务日志。",
                LoaderGuid = loaderGuid,
                BootManagerBefore = bootManager?.RawText,
                BootManagerAfter = bootManagerAfter?.RawText,
                Steps = steps
            };
            var reportFile = PeBootArtifactStore.SaveReport(request.ArtifactDirectory, report);
            await LogAsync("pe.boot.register.completed", planId, loaderGuid).ConfigureAwait(false);
            return new PeBootOutcome(plan, planFile, report, reportFile, []);
        }
        catch (Exception ex) when (ex is BcdException or IOException or InvalidOperationException)
        {
            var cleanupNotes = await CleanupFailedRegisterAsync(
                createdLoaderGuid, createdRamdiskOptions, sequenceSet, pendingSequence).ConfigureAwait(false);
            await LogAsync("pe.boot.register.failed", planId, ex.Message).ConfigureAwait(false);
            return new PeBootOutcome(plan, planFile, null, null, [ex.Message, .. cleanupNotes]);
        }
    }

    /// <summary>卸载一次性 PE 引导（只清理归属本工具的资产）。</summary>
    /// <param name="request">卸载请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果。</returns>
    public async Task<PeBootOutcome> UnregisterAsync(
        PeBootUnregisterRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var state = PeBootArtifactStore.TryReadState(request.ArtifactDirectory);
        var description = state?.Description ?? DefaultDescription;
        var enumAll = await _bcd.EnumAllRawAsync(cancellationToken).ConfigureAwait(false);

        var loaderGuid = state?.LoaderGuid;
        var loaderExists = !string.IsNullOrWhiteSpace(loaderGuid)
            && await _bcd.TryEnumObjectAsync(loaderGuid, cancellationToken).ConfigureAwait(false) is not null;
        if (!loaderExists)
        {
            loaderGuid = BcdOutputParser.TryExtractGuidByDescription(enumAll, description);
            loaderExists = loaderGuid is not null;
        }

        var bootManager = await _bcd.TryEnumObjectAsync(BootManager, cancellationToken).ConfigureAwait(false);
        var pendingSequence = bootManager?.GetValue("bootsequence");
        var pendingOurs = loaderExists
            && string.Equals(pendingSequence, loaderGuid, StringComparison.OrdinalIgnoreCase);

        var staging = string.IsNullOrWhiteSpace(state?.StagingDirectory)
            ? DefaultStagingDirectory
            : state!.StagingDirectory;
        var stagingIsDefault = string.Equals(
            Path.GetFullPath(staging).TrimEnd('\\'),
            Path.GetFullPath(DefaultStagingDirectory).TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);
        var ramdiskOwned = state?.RamdiskOptionsCreatedByUs == true;
        var stagingExists = Directory.Exists(staging);

        var actions = new List<PeBootActionRecord>();
        if (pendingOurs)
        {
            actions.Add(new("delete-value", $"{BootManager} bootsequence", "指向本工具条目，清除"));
        }

        if (loaderExists)
        {
            actions.Add(new("delete-loader", loaderGuid!, "删除加载器条目（/f）"));
        }

        if (ramdiskOwned)
        {
            actions.Add(new("delete-ramdiskoptions", RamdiskOptions, "仅当 ramdisksdipath 仍指向本工具暂存路径"));
        }

        if (stagingExists && stagingIsDefault)
        {
            actions.Add(new("delete-staging", staging, "默认暂存目录，白名单删除"));
        }
        else if (stagingExists)
        {
            actions.Add(new("keep-staging", staging, "非默认暂存目录，保留"));
        }

        if (state is not null)
        {
            actions.Add(new("delete-state", request.ArtifactDirectory, "移除 state.json"));
        }

        var planId = string.Create(
            CultureInfo.InvariantCulture,
            $"pe-boot-unregister-{DateTime.Now:yyyyMMdd-HHmmss}");
        var plan = new PeBootPlan
        {
            PlanId = planId,
            Operation = "unregister",
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            Description = description,
            StagingDirectory = staging,
            Apply = request.Apply,
            Actions = actions,
            TargetLoaderGuid = loaderGuid
        };
        var planFile = PeBootArtifactStore.SavePlan(request.ArtifactDirectory, plan);
        await LogAsync("pe.boot.unregister.plan-saved", planId, planFile).ConfigureAwait(false);

        if (!request.Apply)
        {
            return new PeBootOutcome(plan, planFile, null, null, []);
        }

        var steps = new List<string>();
        var errors = new List<string>();
        try
        {
            if (pendingOurs)
            {
                await _bcd.TryDeleteElementAsync(BootManager, "bootsequence", cancellationToken)
                    .ConfigureAwait(false);
                steps.Add("已清除一次性 bootsequence");
            }
            else if (pendingSequence is not null)
            {
                steps.Add($"bootsequence 指向其他条目（{pendingSequence}），保留");
            }

            if (loaderExists && loaderGuid is not null)
            {
                await _bcd.DeleteObjectAsync(loaderGuid, force: true, cancellationToken).ConfigureAwait(false);
                steps.Add("已删除加载器条目 " + loaderGuid);
            }

            if (ramdiskOwned)
            {
                var ramdisk = await _bcd.TryEnumObjectAsync(RamdiskOptions, cancellationToken).ConfigureAwait(false);
                if (ramdisk is null)
                {
                    steps.Add(RamdiskOptions + " 已不存在");
                }
                else
                {
                    var expectedSdiPath = ComposeSdiPathValue(staging, GetSystemRoot());
                    var actualSdiPath = ramdisk.GetValue("ramdisksdipath");
                    if (string.Equals(actualSdiPath, expectedSdiPath, StringComparison.OrdinalIgnoreCase))
                    {
                        await _bcd.DeleteObjectAsync(RamdiskOptions, force: true, cancellationToken)
                            .ConfigureAwait(false);
                        steps.Add("已删除 " + RamdiskOptions);
                    }
                    else
                    {
                        steps.Add($"{RamdiskOptions} 的 ramdisksdipath（{actualSdiPath}）已被外部修改，保留");
                    }
                }
            }

            if (stagingExists && stagingIsDefault)
            {
                Directory.Delete(staging, recursive: true);
                steps.Add("已删除暂存目录 " + staging);
            }

            PeBootArtifactStore.DeleteState(request.ArtifactDirectory);
            steps.Add("state.json 已移除");

            var bootManagerAfter = await _bcd.TryEnumObjectAsync(BootManager, cancellationToken).ConfigureAwait(false);
            var report = new PeBootReport
            {
                PlanId = planId,
                Operation = "unregister",
                CompletedAtUtc = DateTimeOffset.UtcNow,
                Summary = loaderExists || pendingOurs || ramdiskOwned
                    ? "PE 引导资产已清理。"
                    : "未发现归属本工具的 PE 引导资产，无需清理。",
                LoaderGuid = loaderGuid,
                BootManagerBefore = bootManager?.RawText,
                BootManagerAfter = bootManagerAfter?.RawText,
                Steps = steps
            };
            var reportFile = PeBootArtifactStore.SaveReport(request.ArtifactDirectory, report);
            await LogAsync("pe.boot.unregister.completed", planId, loaderGuid ?? "(none)").ConfigureAwait(false);
            return new PeBootOutcome(plan, planFile, report, reportFile, []);
        }
        catch (Exception ex) when (ex is BcdException or IOException or InvalidOperationException)
        {
            errors.Add(ex.Message);
            await LogAsync("pe.boot.unregister.failed", planId, ex.Message).ConfigureAwait(false);
            return new PeBootOutcome(plan, planFile, null, null, errors);
        }
    }

    /// <summary>查询当前 PE 引导状态。</summary>
    /// <param name="artifactDirectory">工件目录（读 state.json）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态。</returns>
    public async Task<PeBootStatus> GetStatusAsync(
        string artifactDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactDirectory);
        var state = PeBootArtifactStore.TryReadState(artifactDirectory);
        var description = state?.Description ?? DefaultDescription;
        var staging = string.IsNullOrWhiteSpace(state?.StagingDirectory)
            ? DefaultStagingDirectory
            : state!.StagingDirectory;

        var enumAll = await _bcd.EnumAllRawAsync(cancellationToken).ConfigureAwait(false);
        var loaderGuid = state?.LoaderGuid;
        var loaderExists = !string.IsNullOrWhiteSpace(loaderGuid)
            && await _bcd.TryEnumObjectAsync(loaderGuid, cancellationToken).ConfigureAwait(false) is not null;
        if (!loaderExists)
        {
            var byDescription = BcdOutputParser.TryExtractGuidByDescription(enumAll, description);
            loaderExists = byDescription is not null;
            loaderGuid = byDescription;
        }

        var bootManager = await _bcd.TryEnumObjectAsync(BootManager, cancellationToken).ConfigureAwait(false);
        var ramdiskOptions = await _bcd.TryEnumObjectAsync(RamdiskOptions, cancellationToken).ConfigureAwait(false);

        var stagingExists = Directory.Exists(staging);
        var files = new List<PeBootStagedFile>();
        if (stagingExists)
        {
            foreach (var path in Directory.EnumerateFiles(staging))
            {
                files.Add(new PeBootStagedFile(Path.GetFileName(path), new FileInfo(path).Length));
            }

            files.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        }

        string? hookResult = null;
        var hookPath = Path.Combine(staging, "hook-result.log");
        if (File.Exists(hookPath))
        {
            hookResult = ReadHookResult(hookPath);
        }

        return new PeBootStatus
        {
            StagingDirectory = staging,
            StagingExists = stagingExists,
            StagedFiles = files,
            LoaderEntryExists = loaderExists,
            LoaderGuid = loaderExists ? loaderGuid : null,
            PendingBootSequence = bootManager?.GetValue("bootsequence"),
            RamdiskOptionsExists = ramdiskOptions is not null,
            HookResult = hookResult
        };
    }

    private async Task<List<string>> CleanupFailedRegisterAsync(
        string? createdLoaderGuid,
        bool createdRamdiskOptions,
        bool sequenceSet,
        string? pendingSequenceBefore)
    {
        var notes = new List<string>();
        if (sequenceSet)
        {
            try
            {
                if (pendingSequenceBefore is not null)
                {
                    await _bcd.SetElementAsync(BootManager, "bootsequence", pendingSequenceBefore, CancellationToken.None)
                        .ConfigureAwait(false);
                    notes.Add("已恢复先前 bootsequence：" + pendingSequenceBefore);
                }
                else
                {
                    await _bcd.TryDeleteElementAsync(BootManager, "bootsequence", CancellationToken.None)
                        .ConfigureAwait(false);
                    notes.Add("已清除 bootsequence");
                }
            }
            catch (Exception ex) when (ex is BcdException or IOException or InvalidOperationException)
            {
                notes.Add("bootsequence 清理失败：" + ex.Message);
            }
        }

        if (createdLoaderGuid is not null)
        {
            try
            {
                await _bcd.DeleteObjectAsync(createdLoaderGuid, force: true, CancellationToken.None)
                    .ConfigureAwait(false);
                notes.Add("已删除新建加载器条目 " + createdLoaderGuid);
            }
            catch (Exception ex) when (ex is BcdException or IOException or InvalidOperationException)
            {
                notes.Add("加载器条目清理失败：" + ex.Message);
            }
        }

        if (createdRamdiskOptions)
        {
            try
            {
                await _bcd.DeleteObjectAsync(RamdiskOptions, force: true, CancellationToken.None)
                    .ConfigureAwait(false);
                notes.Add("已删除 " + RamdiskOptions);
            }
            catch (Exception ex) when (ex is BcdException or IOException or InvalidOperationException)
            {
                notes.Add(RamdiskOptions + " 清理失败：" + ex.Message);
            }
        }

        return notes;
    }

    /// <summary>读取钩子结果：PE 内 cmd 按 OEM 代码页写 GBK，UTF-8 严格解码失败时回退 936。</summary>
    /// <param name="path">hook-result.log 路径。</param>
    /// <returns>解码文本。</returns>
    private static string ReadHookResult(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes)
                .Trim();
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936).GetString(bytes).Trim();
        }
    }

    private static string ComposeSdiPathValue(string staging, string systemRoot)        => "\\" + staging[systemRoot.Length..]
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Replace('/', '\\') + "\\" + SdiFileName;

    private static string GetSystemRoot()
        => Path.GetPathRoot(Path.GetFullPath(Environment.SystemDirectory))!;

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1 << 20,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static void CopyClearingReadOnly(string source, string destination)
    {
        if (File.Exists(destination))
        {
            File.SetAttributes(destination, FileAttributes.Normal);
        }

        File.Copy(source, destination, overwrite: true);
        File.SetAttributes(destination, FileAttributes.Normal);
    }

    private static PeBootOutcome Fail(string error) => new(null, null, null, null, [error]);

    private Task LogAsync(string message, string target, string? detail)
        => _logger?.LogAsync(
            LogEntry.Create(
                LogLevel.Information,
                message,
                null,
                new Dictionary<string, object?>
                {
                    ["target"] = target,
                    ["detail"] = detail
                }),
            CancellationToken.None) ?? Task.CompletedTask;
}
