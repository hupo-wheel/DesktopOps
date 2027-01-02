using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Deployment;
using DesktopOps.Core.Images;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Manifests.P4C;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Remote;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Cli.Commands;

/// <summary>deploy 命令：闸门 2 仅放行 --plan（方案 R，dry-run 零写盘）。</summary>
internal static class DeployCommands
{
    private static readonly JsonSerializerOptions PrintOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private const long Gib = 1024L * 1024 * 1024;
    private const long Mib = 1024L * 1024;

    /// <summary>执行 deploy。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码：0 计划通过；2 守门阻断；4 环境错误。</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        if (IsHelp(args[0]))
        {
            PrintUsage();
            return 0;
        }

        string[] optionsArguments;
        if (args[0].StartsWith("--", StringComparison.Ordinal))
        {
            optionsArguments = args;
        }
        else if (string.Equals(args[0], "plan", StringComparison.OrdinalIgnoreCase))
        {
            optionsArguments = args[1..];
        }
        else if (string.Equals(args[0], "bcd-authorize", StringComparison.OrdinalIgnoreCase))
        {
            return await RunBcdAuthorizeAsync(CommandOptions.Parse(args[1..])).ConfigureAwait(false);
        }
        else
        {
            Console.Error.WriteLine("未知子命令：" + args[0]);
            PrintUsage();
            return 2;
        }

        var options = CommandOptions.Parse(optionsArguments);

        // 闸门 3：两段式执行链（--stage host|deploy）。默认 dry-run，真实执行需 --allow-mutations 且用户显式批准。
        var stage = options.Get("stage");
        if (stage is not null)
        {
            if (stage == "true")
            {
                throw new UsageException("--stage 必须为 host 或 deploy。");
            }

            return await StageCommands.RunAsync(stage.Trim().ToLowerInvariant(), options)
                .ConfigureAwait(false);
        }

        if (options.Has("allow-mutations"))
        {
            throw new UsageException("闸门 2 未放行真实执行：deploy --plan 目前仅支持 dry-run 零写盘。");
        }

        if (!options.Has("plan"))
        {
            throw new UsageException("闸门 2 仅提供 --plan 演练；请追加 --plan。");
        }

        return await RunPlanAsync(options).ConfigureAwait(false);
    }

    private static async Task<int> RunPlanAsync(CommandOptions options)
    {
        var host = options.Get("target")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_HOST");
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new UsageException("必须显式指定 --target <host>（或设置环境变量 DESKTOPOPS_VM_HOST）；禁止默认目标。");
        }

        var iso = Path.GetFullPath(options.Require("iso"));
        if (!File.Exists(iso))
        {
            throw new UsageException("ISO 文件不存在：" + iso);
        }

        var manifestRoot = options.Get("manifest-root")
            ?? CliRuntime.FindRepositoryDirectory(Path.Combine("manifests", "p4c"));
        var manifests = P4CManifestLoader.Load(manifestRoot);
        var mode = (options.Get("mode") ?? manifests.Deploy.Mode?.Default ?? "R").ToUpperInvariant();
        if (mode != "R")
        {
            throw new UsageException("闸门 2 仅放行方案 R 的 --plan 演练；方案 F/C 待后续放行。");
        }

        var port = options.GetInt("port", 5985);
        var credential = options.Get("credential")
            ?? Environment.GetEnvironmentVariable("DESKTOPOPS_VM_CREDENTIAL")
            ?? "vm";

        using var sink = CliRuntime.CreateLogger(out var logger);
        var paths = DesktopOpsPaths.CreateDefault();
        var processRunner = new ProcessRunner(logger);

        // 1) 远程只读磁盘探测（Get-Disk / Get-Partition / Get-Volume，零写操作）
        var credentialStore = new DpapiFileCredentialStore(Path.Combine(paths.RootDirectory, "credentials"));
        var executor = new WinRmRemoteExecutor(
            processRunner,
            new RemoteTarget(host.Trim(), port),
            credentialStore,
            credential.Trim(),
            logger);
        Console.WriteLine("正在对目标机执行只读磁盘探测（Get-Disk/Get-Partition/Get-Volume）…");
        var probe = await executor.RunAsync(new RemoteRequest("p4c.deploy.layout-probe", EspProbeScripts.Layout))
            .ConfigureAwait(false);
        if (!probe.Succeeded)
        {
            Console.Error.WriteLine("磁盘探测失败（退出码 " + probe.ExitCode.ToString(CultureInfo.InvariantCulture) + "）：");
            Console.Error.WriteLine(probe.Message ?? probe.StandardError);
            return 4;
        }

        var snapshot = EspProbeParser.Parse(probe.Json ?? "null");

        // 2) ISO 自生成指纹 + 只读挂载探测（finally 卸载）
        Console.WriteLine("正在计算 ISO SHA256（工具自生成指纹，只读）…");
        var sha256 = await ImageHasher.ComputeSha256Async(iso).ConfigureAwait(false);
        Console.WriteLine("正在只读挂载探测 ISO（完成后自动卸载并复查）…");
        var inspector = new ImageInspector(
            new DismService(processRunner),
            new PowerShellIsoMounter(processRunner),
            logger);
        var inspection = await inspector.InspectAsync(iso).ConfigureAwait(false);

        // 3) 定位目标磁盘 / Windows 分区 / 恢复分区 / ESP
        var systemVolume = FindSystemVolume(snapshot);
        var systemPartition = systemVolume is null ? null : FindPartitionForVolume(snapshot, systemVolume);
        if (systemPartition is null)
        {
            throw new UsageException(
                "无法从探测结果定位系统盘分区（SystemDrive=" + (snapshot.SystemDrive ?? "未知")
                + "）；闸门 2 演练需要目标盘为当前系统盘。");
        }

        var requestedDisk = options.Has("disk") ? options.GetInt("disk", systemPartition.DiskNumber) : systemPartition.DiskNumber;
        if (requestedDisk != systemPartition.DiskNumber)
        {
            throw new UsageException(
                "闸门 2 在线演练仅支持目标盘=当前系统盘（方案 R 在 WinPE 下按磁盘探测重新定位）；请勿使用 --disk 指向其他磁盘。");
        }

        var diskNumber = systemPartition.DiskNumber;
        var disk = snapshot.Disks.FirstOrDefault(item => item.Number == diskNumber);
        var diskPartitions = snapshot.Partitions.Where(item => item.DiskNumber == diskNumber).ToArray();
        var msrPresent = diskPartitions.Any(item => GptPartitionTypes.Matches(item.GptType, GptPartitionTypes.Msr));
        var recoveryPartition = diskPartitions.FirstOrDefault(item =>
            GptPartitionTypes.Matches(item.GptType, GptPartitionTypes.Recovery));
        var recoveryVolume = recoveryPartition is null ? null : FindVolumeForPartition(snapshot, recoveryPartition);
        var recoveryAdjacent = recoveryPartition is not null
            && recoveryPartition.PartitionNumber == systemPartition.PartitionNumber + 1;

        var espCandidates = snapshot.EspCandidates
            .Where(item => item.DiskNumber == diskNumber)
            .ToArray();
        EspSelectionResult esp;
        var espChoice = options.Get("esp");
        if (!string.IsNullOrWhiteSpace(espChoice) && espChoice != "true")
        {
            esp = ParseEspChoice(espChoice, espCandidates);
        }
        else
        {
            esp = EspSelector.Select(espCandidates);
        }

        var selectedIndex = ValidateIndex(options, inspection);
        var isUefi = string.Equals(snapshot.FirmwareType, "UEFI", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrWhiteSpace(snapshot.FirmwareType)
                && string.Equals(disk?.PartitionStyle, "GPT", StringComparison.OrdinalIgnoreCase));

        // 4) 缓存检查（只读；零写盘）
        var cacheRoot = ImageCommands.ResolveCacheRoot(options, out _);
        var margin = 1d + ((manifests.Deploy.Cache?.SpaceMarginPercent ?? 0) / 100d);
        var cacheRequiredBytes = (long)Math.Ceiling(inspection.ImageFileSizeBytes * margin);
        var cacheStore = new ImageCacheStore(cacheRoot);
        var cacheInspection = await cacheStore.InspectAsync(sha256, cacheRequiredBytes).ConfigureAwait(false);

        // 5) features 计划（仅 wim 可离线启用；esd 记第四态跳过；提权复核前一律 NotEvaluated）
        var isElevated = HostElevation.IsProcessElevated();
        var sxsPath = inspection.DriveLetter.TrimEnd('\\') + "\\" + "sources\\sxs";
        var featurePlans = FeatureCatalog.Plan(
            manifests.Features.Features,
            inspection.Format,
            inspection.HasSxs,
            mountedImagePath: null,
            sxsPath,
            elevationVerified: isElevated);

        // 6) 规则评估
        var inputs = new DeployRuleInputs
        {
            TargetExplicitNonLocal = true,
            IsUefi = isUefi,
            DiskIsGpt = string.Equals(disk?.PartitionStyle, "GPT", StringComparison.OrdinalIgnoreCase),
            DiskOnlineWritable = disk?.IsReadOnly != true,
            TargetIsRunningSystem = disk?.IsSystem == true || disk?.IsBoot == true,
            PlanMode = true,
            WindowsPartitionSizeBytes = systemPartition.Size ?? 0,
            WindowsMinimumSizeBytes = (manifests.Deploy.Partitioning?.WindowsMinimumSizeGb ?? 20) * Gib,
            Format = inspection.Format,
            EspDecision = esp.Kind,
            MsrPresent = msrPresent,
            RecoveryPresent = recoveryPartition is not null,
            RecoveryAdjacentToWindows = recoveryAdjacent,
            RecoverySizeBytes = recoveryVolume?.Size,
            RecoveryFreeBytes = recoveryVolume?.SizeRemaining,
            RecoveryMinimumSizeBytes = (manifests.Deploy.Partitioning?.RecoveryMinimumSizeMb ?? 990) * Mib,
            RecoveryMinimumFreeBytes = (manifests.Deploy.Partitioning?.RecoveryMinimumFreeMb ?? 250) * Mib,
            CacheState = cacheInspection.State,
            CacheRequiredBytes = cacheRequiredBytes,
            IsoUnmountGuaranteed = true,
            FeaturesMissingSource = !inspection.HasSxs,
            FeaturesRequireOfflineSkip = inspection.Format == ImageFileFormat.Esd,
            ConfirmTokenProvided = false,
            BcdOverwriteProvided = false,
            TripleGateSatisfied = true,
            IsElevated = isElevated
        };
        var evaluations = DeployRuleEvaluator.Evaluate(inputs);
        var blockedReasons = evaluations
            .Where(item => item.Outcome == DeployRuleOutcome.Blocked)
            .Select(item => item.Rule.Id + " " + item.Rule.Title + "：" + item.Message)
            .ToList();
        if (esp.Kind == EspSelectionKind.NeedsUserSelection)
        {
            blockedReasons.Add("需用户指定 ESP（--esp <磁盘>:<分区>）："
                + string.Join("；", esp.Candidates.Select(candidate => candidate.Display)));
        }

        // 7) 确认串样例与模板渲染
        string? tokenSample = null;
        if (esp.Kind is EspSelectionKind.AutoSelected or EspSelectionKind.UserSelected)
        {
            try
            {
                tokenSample = DeployConfirmTokens.BuildRToken(
                    diskNumber,
                    systemPartition.PartitionNumber,
                    BuildTokenDiscriminator(systemVolume?.FileSystemLabel),
                    systemPartition.Size ?? 0);
            }
            catch (ArgumentException)
            {
                blockedReasons.Add("无法构造四要素主确认串：Windows 分区容量不足 1 GB 或卷标判别串不可用。");
            }
        }

        var templateRoot = options.Get("templates-root")
            ?? CliRuntime.FindRepositoryDirectory(Path.Combine("templates", "diskpart"));
        var templatePath = Path.Combine(templateRoot, P4CDeployPolicy.PlanRDiskpartTemplate);
        var templateText = await File.ReadAllTextAsync(templatePath).ConfigureAwait(false);
        var rendered = DiskpartTemplateRenderer.Render(
            templateText,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DISK_NUMBER"] = diskNumber.ToString(CultureInfo.InvariantCulture),
                ["WINDOWS_PARTITION_INDEX"] = systemPartition.PartitionNumber.ToString(CultureInfo.InvariantCulture),
                ["WINDOWS_LABEL"] = BuildTemplateLabel(systemVolume?.FileSystemLabel),
                ["WINDOWS_LETTER"] = "W"
            });

        // 8) 组装报告并落盘（本地 JSON 证据；目标机零写盘、缓存零写盘）
        var generatedAt = DateTimeOffset.UtcNow;
        var planId = "p4c-deploy-R-" + generatedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-dryrun";
        var report = new DeployPlanReport(
            planId,
            true,
            host.Trim(),
            mode,
            generatedAt,
            new DeployIsoSection(
                inspection.IsoPath,
                sha256,
                inspection.DriveLetter,
                inspection.ImageFile,
                inspection.ImageFileSizeBytes,
                inspection.Format,
                inspection.HasSxs,
                inspection.Indexes.Count,
                selectedIndex,
                inspection.InspectionSource,
                inspection.Warnings),
            new DeployCacheSection(
                cacheInspection.State,
                cacheInspection.CacheKey,
                cacheInspection.EntryDirectory,
                cacheInspection.RequiredBytes,
                cacheInspection.FreeBytes,
                cacheInspection.Message),
            new DeployDiskSection(
                diskNumber,
                disk?.PartitionStyle,
                disk?.IsBoot,
                disk?.IsSystem,
                disk?.Size,
                systemPartition.PartitionNumber,
                systemPartition.Size ?? 0,
                systemVolume?.FileSystemLabel,
                systemVolume?.DriveLetter,
                msrPresent,
                recoveryPartition is not null,
                recoveryAdjacent),
            new DeployEspSection(esp.Kind, esp.Selected, esp.Candidates, esp.Message),
            evaluations,
            featurePlans,
            new DeployTemplateSection(templatePath, rendered),
            new DeployConfirmSection(
                tokenSample,
                P4CDeployPolicy.RTokenFormat,
                P4CDeployPolicy.BcdApprovalMode,
                BcdApprovalRequired: true),
            blockedReasons.Count > 0,
            blockedReasons);

        var outputPath = options.Get("out");
        outputPath = string.IsNullOrWhiteSpace(outputPath) || outputPath == "true"
            ? Path.Combine(paths.RootDirectory, "artifacts", planId + ".json")
            : Path.GetFullPath(outputPath);
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        await File.WriteAllTextAsync(
            outputPath,
            JsonSerializer.Serialize(report, PrintOptions),
            Utf8NoBom).ConfigureAwait(false);

        PrintSummary(report, outputPath);
        return report.Blocked ? 2 : 0;
    }

    private static async Task<int> RunBcdAuthorizeAsync(CommandOptions options)
    {
        var planPath = options.Get("plan");
        if (string.IsNullOrWhiteSpace(planPath) || planPath == "true")
        {
            throw new UsageException("deploy bcd-authorize 必须提供 --plan <deploy-plan.json>。");
        }

        var fullPlanPath = Path.GetFullPath(planPath);
        if (!File.Exists(fullPlanPath))
        {
            throw new UsageException("计划文件不存在：" + fullPlanPath);
        }

        var schemaVersion = PeekSchemaVersion(fullPlanPath);
        DeploymentPlan? v2Plan = null;
        PeGuidedPlan? v1Plan = null;
        BcdApprovalContext context;
        var modeIsProbe = false;
        var modeIsAuto = false;
        if (schemaVersion >= DeploymentPlan.CurrentSchemaVersion)
        {
            v2Plan = DeploymentPlanStore.TryLoad(fullPlanPath, out var v2Error)
                ?? throw new UsageException("读取 v2 部署计划失败：" + v2Error);
            var errors = DeploymentPlanValidator.Validate(v2Plan, DeploymentPlanValidationMode.Prepare);
            if (errors.Count > 0)
            {
                Console.Error.WriteLine("部署计划校验失败：");
                foreach (var error in errors)
                {
                    Console.Error.WriteLine("  - " + error);
                }

                return 2;
            }

            modeIsProbe = v2Plan.Mode == DeploymentPlanMode.Probe;
            modeIsAuto = v2Plan.Mode == DeploymentPlanMode.Auto;
            context = BcdApprovalPlanBinding.CreateV2Context(v2Plan);
        }
        else
        {
            v1Plan = PeGuidedPlanStore.TryLoad(fullPlanPath, out var v1Error)
                ?? throw new UsageException("读取 v1 部署计划失败：" + v1Error);
            var errors = PeGuidedPlanValidator.Validate(v1Plan, validateBcdApproval: false);
            if (errors.Count > 0)
            {
                Console.Error.WriteLine("部署计划校验失败：");
                foreach (var error in errors)
                {
                    Console.Error.WriteLine("  - " + error);
                }

                return 2;
            }

            modeIsProbe = v1Plan.Mode == PeGuidedMode.Probe;
            modeIsAuto = v1Plan.Mode == PeGuidedMode.Auto;
            context = BcdApprovalPlanBinding.CreateV1Context(v1Plan);
        }

        if (modeIsProbe)
        {
            Console.Error.WriteLine("probe 模式只渲染 dry-run 计划，不需要 BCD 授权信封。");
            return 2;
        }

        if (!modeIsAuto && !BcdApprovalCli.IsInteractiveConsole())
        {
            Console.Error.WriteLine(
                "BCD 授权签发失败：人工模式需要可见交互桌面（请运行 deploy bcd-authorize 签名）；auto 计划会自动使用无人值守机器密钥签发，不会弹窗或降级为静态口令。");
            return 2;
        }

        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var planDirectory = Path.GetDirectoryName(fullPlanPath)!;
        var protectionMode = modeIsAuto
            ? BcdApprovalProtectionMode.Unattended
            : BcdApprovalProtectionMode.Interactive;
        CngBcdApprovalResult signed;
        try
        {
            using var service = BcdApprovalCli.CreateService(runner, protectionMode);
            signed = await service.SignAsync(new CngBcdApprovalRequest(
                    context,
                    modeIsAuto ? 0 : BcdApprovalCli.ConsoleWindowHandle))
                .ConfigureAwait(false);
            await service.StageTrustAnchorAsync(planDirectory).ConfigureAwait(false);
        }
        catch (BcdApprovalException exception)
        {
            Console.Error.WriteLine("BCD 授权签发失败：" + exception.Message);
            return 2;
        }

        var selfCheckErrors = BcdApprovalCli.VerifyWithTrustAnchor(
            signed.TrustFilePath, signed.Token, context, DateTimeOffset.UtcNow);
        if (selfCheckErrors.Count > 0)
        {
            Console.Error.WriteLine("签发自检失败：" + string.Join("；", selfCheckErrors));
            return 2;
        }

        if (modeIsAuto)
        {
            var now = DateTimeOffset.UtcNow;
            if (v2Plan is not null)
            {
                var authorized = v2Plan.Authorization is null
                    ? DeploymentPlanHasher.Authorize(v2Plan, AuthorizationSource.ExpertFinal, now)
                    : v2Plan;
                var updated = authorized with { BcdApproval = new DeploymentBcdApproval(signed.Token) };
                var errors = DeploymentPlanValidator.Validate(updated);
                if (errors.Count > 0)
                {
                    Console.Error.WriteLine("写入 bcdApproval 后计划校验失败：" + string.Join("；", errors));
                    return 2;
                }

                DeploymentPlanStore.Save(updated, planDirectory);
            }
            else if (v1Plan is not null)
            {
                var updated = v1Plan with { BcdToken = signed.Token };
                var errors = PeGuidedPlanValidator.Validate(updated);
                if (errors.Count > 0)
                {
                    Console.Error.WriteLine("写入 bcdToken 后计划校验失败：" + string.Join("；", errors));
                    return 2;
                }

                PeGuidedPlanStore.Save(updated, planDirectory);
            }
        }

        var outPath = options.Get("out");
        if (!string.IsNullOrWhiteSpace(outPath) && outPath != "true")
        {
            var fullOut = Path.GetFullPath(outPath);
            var outDirectory = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(outDirectory))
            {
                Directory.CreateDirectory(outDirectory);
            }

            await File.WriteAllTextAsync(fullOut, signed.Token, Utf8NoBom).ConfigureAwait(false);
        }

        Console.WriteLine("BCD 签名授权信封已签发：");
        Console.WriteLine("  计划哈希：" + context.PlanSha256);
        Console.WriteLine("  作业标识：" + context.JobId);
        Console.WriteLine("  公钥 keyId：" + signed.KeyId);
        Console.WriteLine("  有效期至：" + signed.Payload.ExpiresAtUtc.ToString("o", CultureInfo.InvariantCulture));
        Console.WriteLine("  信任公钥：" + BcdTrustAnchorStore.GetStagedTrustPath(planDirectory, unattended: modeIsAuto));
        if (!string.IsNullOrWhiteSpace(outPath) && outPath != "true")
        {
            Console.WriteLine("  信封文件：" + Path.GetFullPath(outPath));
        }

        Console.WriteLine(modeIsAuto
            ? "  已把 bcdApproval 写回 auto 计划并补齐一次性人工授权。"
            : "  手动模式：计划文件不固化信封；请在 PE 向导粘贴下方信封（有效期不超过 10 分钟）。");
        Console.WriteLine();
        Console.WriteLine(signed.Token);
        return 0;
    }

    private static int PeekSchemaVersion(string planFile)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(planFile));
            if (document.RootElement.TryGetProperty("schemaVersion", out var element)
                && element.TryGetInt32(out var version))
            {
                return version;
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return 1;
    }

    private static ProbeVolume? FindSystemVolume(EspProbeSnapshot snapshot)
    {
        var systemDrive = (snapshot.SystemDrive ?? "C:").TrimEnd(':');
        return snapshot.Volumes.FirstOrDefault(volume =>
            string.Equals(volume.DriveLetter, systemDrive, StringComparison.OrdinalIgnoreCase));
    }

    private static ProbePartition? FindPartitionForVolume(EspProbeSnapshot snapshot, ProbeVolume volume)
    {
        if (string.IsNullOrWhiteSpace(volume.Path))
        {
            return null;
        }

        var path = volume.Path.TrimEnd('\\');
        return snapshot.Partitions.FirstOrDefault(partition =>
            partition.AccessPaths.Any(access =>
                string.Equals(access.TrimEnd('\\'), path, StringComparison.OrdinalIgnoreCase)));
    }

    private static ProbeVolume? FindVolumeForPartition(EspProbeSnapshot snapshot, ProbePartition partition)
    {
        foreach (var access in partition.AccessPaths)
        {
            var path = access.TrimEnd('\\');
            var volume = snapshot.Volumes.FirstOrDefault(item =>
                string.Equals(item.Path?.TrimEnd('\\'), path, StringComparison.OrdinalIgnoreCase));
            if (volume is not null)
            {
                return volume;
            }
        }

        return null;
    }

    private static EspSelectionResult ParseEspChoice(
        string choice,
        IReadOnlyList<EspCandidate> candidates)
    {
        var parts = choice.Split(':');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var diskNumber)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var partitionNumber))
        {
            throw new UsageException("--esp 格式必须为 <磁盘序号>:<分区号>，例如 --esp 0:2。");
        }

        try
        {
            return EspSelector.SelectByUser(candidates, diskNumber, partitionNumber);
        }
        catch (ArgumentException exception)
        {
            throw new UsageException(exception.Message);
        }
    }

    private static int? ValidateIndex(CommandOptions options, IsoInspection inspection)
    {
        var indexText = options.Get("index");
        if (string.IsNullOrWhiteSpace(indexText) || indexText == "true")
        {
            return null;
        }

        if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            throw new UsageException("--index 必须是整数。");
        }

        var match = inspection.Indexes.FirstOrDefault(item => item.Index == index);
        return match is not null
            ? index
            : throw new UsageException(string.Create(
                CultureInfo.InvariantCulture,
                $"索引 {index} 不存在；可用索引：{string.Join(", ", inspection.Indexes.Select(item => item.Index))}。"));
    }

    private static string BuildTemplateLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "WINDOWS";
        }

        var characters = label.Trim()
            .Where(character => char.IsAsciiLetterOrDigit(character) || character is ' ' or '.' or '_' or '-')
            .ToArray();
        var text = new string(characters).Trim();
        if (text.Length == 0)
        {
            return "WINDOWS";
        }

        return text.Length <= 11 ? text : text[..11].TrimEnd();
    }

    private static string BuildTokenDiscriminator(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "WINDOWS";
        }

        var characters = label.Trim()
            .Where(character => char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_'
                || (character >= '\u4e00' && character <= '\u9fff'))
            .ToArray();
        return characters.Length == 0 ? "WINDOWS" : new string(characters);
    }

    private static void PrintSummary(DeployPlanReport report, string outputPath)
    {
        Console.WriteLine();
        Console.WriteLine("=== P4-C 部署计划（方案 " + report.Mode + "，dry-run，零写盘）===");
        Console.WriteLine("计划：" + report.PlanId);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"目标：{report.Host}；系统盘 {report.Disk.WindowsDriveLetter ?? "未知"}（磁盘 {report.Disk.DiskNumber}，{report.Disk.PartitionStyle ?? "未知"}）；UEFI/固件见 JSON"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Windows 分区：分区 {report.Disk.WindowsPartitionNumber}；容量 {report.Disk.WindowsPartitionSizeBytes / (1024d * 1024 * 1024):0.##} GB；卷标 {report.Disk.WindowsVolumeLabel ?? "（无）"}"));
        Console.WriteLine("ESP 决策：" + report.Esp.Decision + "｜" + report.Esp.Message);
        foreach (var candidate in report.Esp.Candidates)
        {
            Console.WriteLine("  - " + candidate.Display);
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"缓存：{report.Cache.State}｜需要 {report.Cache.RequiredBytes / (1024d * 1024 * 1024):0.#} GB｜{report.Cache.Message}"));
        foreach (var feature in report.Features)
        {
            Console.WriteLine("features：" + feature.Name + " → " + feature.Outcome + "｜" + feature.Message);
        }

        var blocked = report.Rules.Count(item => item.Outcome == DeployRuleOutcome.Blocked);
        var warnings = report.Rules.Count(item => item.Outcome == DeployRuleOutcome.Warning);
        var notEvaluated = report.Rules.Count(item => item.Outcome == DeployRuleOutcome.NotEvaluated);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"规则：Blocked {blocked}｜Warning {warnings}｜待执行前复核 {notEvaluated}｜Pass {report.Rules.Count - blocked - warnings - notEvaluated}（逐条结果见 JSON）"));
        Console.WriteLine("确认串样例：" + (report.Confirm.RConfirmTokenSample ?? "（尚不可构造）"));
        Console.WriteLine("BCD 覆盖授权：" + report.Confirm.BcdApprovalMode
            + "（需要 CNG 签名的 BCDSIG-v1 授权信封，绑定本计划哈希与目标；旧静态口令已废弃）");
        Console.WriteLine("模板预览（方案 R）：");
        foreach (var line in report.Template.RenderedPreview.Split('\n'))
        {
            Console.WriteLine("  " + line);
        }

        Console.WriteLine("证据：" + outputPath);
        if (report.Blocked)
        {
            Console.WriteLine("结论：被阻断，需处理以下项后再重跑计划：");
            foreach (var reason in report.BlockedReasons)
            {
                Console.WriteLine("  - " + reason);
            }
        }
        else
        {
            Console.WriteLine("结论：dry-run 计划通过（未对目标机与缓存执行任何写操作）；等待人工核对后再议闸门 3。");
        }
    }

    private static bool IsHelp(string value) => value is "help" or "--help" or "-h";

    private static void PrintUsage()
    {
        Console.WriteLine("用法：DesktopOps.Cli deploy --plan --target <host> --iso <file> [选项]");
        Console.WriteLine("      DesktopOps.Cli deploy bcd-authorize --plan <deploy-plan.json> [--out <envelope.txt>]");
        Console.WriteLine("      DesktopOps.Cli deploy --stage host [--dry-run|--allow-mutations] --vmx <file> --iso <file> [--snapshot-name <name>] [--vmrun <path>] [--out <json>]");
        Console.WriteLine("      DesktopOps.Cli deploy --stage deploy [--dry-run|--allow-mutations] [--disk <n>] [--windows-partition <n>] [--esp-partition <n>] [--windows-size-gb <n>] [--index <n>] [选项]");
        Console.WriteLine();
        Console.WriteLine("  --plan              必填；闸门 2 仅支持 dry-run 演练");
        Console.WriteLine("  --target <host>     必填（或环境变量 DESKTOPOPS_VM_HOST）；禁止默认目标");
        Console.WriteLine("  --iso <file>        必填；ISO 由工具只读挂载并在 finally 中卸载");
        Console.WriteLine("  --mode R            闸门 2 仅放行方案 R");
        Console.WriteLine("  --esp <disk>:<part> 多个合法 ESP 时必须显式指定");
        Console.WriteLine("  --index <n>         指定 install 索引（须存在于 Get-ImageInfo 列表）");
        Console.WriteLine("  --port/--credential  WinRM 端口与 DPAPI 凭据名（默认 5985 / vm）");
        Console.WriteLine("  --manifest-root/--templates-root/--cache-root/--out  覆盖默认路径");
        Console.WriteLine();
        Console.WriteLine("闸门 3（默认 dry-run；真实执行必须 --allow-mutations 且经用户显式批准）：");
        Console.WriteLine("  --stage host        宿主机段：快照→校验→关 VM→挂 ISO→引导顺序→启动");
        Console.WriteLine("  --vmrun <path>      vmrun.exe 路径（默认 C:\\Program Files\\VMware\\VMware Workstation\\vmrun.exe）");
        Console.WriteLine("  --stage deploy      WinRE 段：环境/提权/确认串守门→盘符→复测→格式化→Apply-Image→bcdboot→NetFx3→unattend");
        Console.WriteLine("  --confirm-token     deploy 段四要素主确认串（如 DEPLOY-R-0-3-WINDOWS-63）");
        Console.WriteLine("  --bcd-token         deploy 段 BCD 覆盖签名授权信封（BCDSIG-v1.<payload>.<signature>；旧静态口令已废弃）");
        Console.WriteLine("  --bcd-public-key    deploy 段 BCD 授权信任公钥路径（暂存目录 security\\bcd-trust-v1.pub）");
        Console.WriteLine("  --bcd-plan-sha256   deploy 段信封绑定的计划哈希（与 --bcd-token 配套，64 位十六进制）");
        Console.WriteLine("  --bcd-job-id        deploy 段信封绑定的作业标识（与 --bcd-token 配套）");
        Console.WriteLine();
        Console.WriteLine("BCD 授权：deploy bcd-authorize --plan <deploy-plan.json> [--out <envelope.txt>]");
        Console.WriteLine("  通过本机 CNG 私钥（ForceHighProtection 弹窗确认）签发 BCDSIG-v1 信封，绑定计划哈希/目标/作业，有效期 <=10 分钟（auto 计划改用无人值守机器密钥，<=45 分钟）；");
        Console.WriteLine("  首次使用会创建不可导出的机器密钥并把信任公钥写入暂存目录 security\\bcd-trust-v1.pub；auto 计划会写回 bcdApproval。");
        Console.WriteLine("  --disk/--windows-partition/--esp-partition/--windows-size-gb/--index  目标磁盘与映像索引；缺省取 manifests/p4c/deploy.yaml 的 stage 段");
        Console.WriteLine("  --share-unc/--share-letter/--windows-letter/--esp-letter/--windows-label/--discriminator  同上；--manifest-root 可显式指定清单目录");
        Console.WriteLine("  --media-root        覆盖 WinPE 下的 ISO 挂载根（默认自动探测）");
        Console.WriteLine("  --boot-mode         引导固件模式 auto|uefi|legacy（默认 auto：PE 内按 PEFirmwareType 探测；legacy=MBR+活动分区+bcdboot /f BIOS，无需 ESP）");
        Console.WriteLine("  --driver-dirs       离线驱动目录（; 分隔；解压到含 .inf 的目录层，DISM /Add-Driver /Recurse；如 USB 3.0/NVMe/AHCI）");
        Console.WriteLine("  --driver-packages   离线补丁包（; 分隔；.msu/.cab，如 NVMe 补丁 KB2990941/KB3087873）");
        Console.WriteLine("  --first-boot-evidence  deploy 段：注册首登 SYSTEM onlogon 任务（证据标记 + 清理报告；执行后自删）");
        Console.WriteLine("  --first-boot-evidence-share <unc>  首登证据与清理报告额外复制到共享（可选；缺省只写新系统本地）");
        Console.WriteLine();
        Console.WriteLine("零写盘：目标机仅 Get-Disk/Get-Partition/Get-Volume 只读探测；缓存不导入；仅写本地 JSON 证据。");
    }
}
