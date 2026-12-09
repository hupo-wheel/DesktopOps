using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DesktopOps.Core.Execution;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Manifests.P4B;
using DesktopOps.Infrastructure.Paths;

namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>按 profiles.yaml 构建 P4-B 步骤列表；红线步骤由 P4BRemoteStep 内的批准门控。</summary>
public static partial class P4BPlanFactory
{
    private static readonly Dictionary<string, string> SchemeGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["balanced"] = "381b4222-f694-41f0-9685-ff5bb260df2e",
        ["high-performance"] = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
        ["power-saver"] = "a1841308-3541-4fab-bc81-f71556f20b4a"
    };

    private static readonly Dictionary<string, (string Sub, string Setting, int Which)> TimeoutGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["standby-ac"] = ("238C9FA8-0AAD-41ED-83F4-97BE242C8F20", "29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA", 1),
        ["standby-dc"] = ("238C9FA8-0AAD-41ED-83F4-97BE242C8F20", "29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA", 2),
        ["hibernate-ac"] = ("238C9FA8-0AAD-41ED-83F4-97BE242C8F20", "9D7815A6-7EE4-497E-8888-515A05F02364", 1),
        ["hibernate-dc"] = ("238C9FA8-0AAD-41ED-83F4-97BE242C8F20", "9D7815A6-7EE4-497E-8888-515A05F02364", 2),
        ["monitor-ac"] = ("7516B95F-F776-4464-8C53-06167F40CC99", "3C0BC021-C8A8-4E07-A973-6B14CBCB2B7E", 1),
        ["monitor-dc"] = ("7516B95F-F776-4464-8C53-06167F40CC99", "3C0BC021-C8A8-4E07-A973-6B14CBCB2B7E", 2)
    };

    private const string HkcuLayoutKey = "Software\\Policies\\Microsoft\\Windows\\Explorer";
    private const string HkcuLayoutName = "StartLayoutFile";

    private static readonly HashSet<string> ApprovalRequiredPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "B11-secedit-apply", "B80-", "B85-", "B86-", "B71-wu-scan-install", "B72-optional-features", "B89-oem-uninstall"
    };

    /// <summary>构建步骤列表。</summary>
    /// <param name="set">已校验清单。</param>
    /// <param name="profileId">配置标识。</param>
    /// <param name="executor">远程执行器。</param>
    /// <param name="journalStore">步骤日志（复核步骤使用）。</param>
    /// <param name="planId">计划标识（复核步骤使用）。</param>
    /// <param name="approvals">已批准步骤标识。</param>
    /// <returns>按顺序排列的步骤。</returns>
    public static IReadOnlyList<IStep> Create(
        P4BManifestSet set,
        string profileId,
        IRemoteExecutor executor,
        IStepJournalStore journalStore,
        string planId,
        IReadOnlyCollection<string> approvals)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(journalStore);
        var profile = set.Profiles.Profiles.FirstOrDefault(
            item => string.Equals(item.Id, profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new P4BManifestException(
                "profiles.yaml",
                "未知 profile：" + profileId + "（可用：" + string.Join(",", set.Profiles.Profiles.Select(static p => p.Id)) + "）");

        var context = new ManifestContext(set);
        var steps = new List<IStep>();
        var scriptFactories = new Dictionary<string, Func<StepContext, string?>>(StringComparer.Ordinal);
        var probes = new List<(string ProbeId, Func<StepContext, string?> Factory)>();

        foreach (var stepId in profile.Steps)
        {
            switch (stepId)
            {
                case "B00-audit-pre":
                    scriptFactories[stepId] = _ => context.BuildSnapshot("B00-audit-pre");
                    steps.Add(Remote(stepId, "操作前快照", false, scriptFactories[stepId]));
                    break;
                case "B01-backup-state":
                    scriptFactories[stepId] = ctx => context.BuildBackup(ctx.DryRun);
                    steps.Add(Remote(stepId, "备份受管状态（回滚原点）", false, scriptFactories[stepId]));
                    break;
                case "B10-secedit-template":
                    steps.Add(new P4BLocalStep(
                        stepId,
                        "生成 secedit 模板（人工审阅）",
                        "由 security-baseline.yaml 生成 INF，写入本地 templates 目录并附 SHA256。",
                        (ctx, ct) => GenerateSeceditTemplateAsync(set, ctx, ct)));
                    break;
                case "B11-secedit-apply":
                    scriptFactories[stepId] = ctx => context.BuildSecedit(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildSecedit(dryRun: true)));
                    steps.Add(Remote(stepId, "应用安全基线（secedit）", true, scriptFactories[stepId]));
                    break;
                case "B20-region":
                    scriptFactories[stepId] = ctx => context.BuildRegion(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildRegion(dryRun: true)));
                    steps.Add(Remote(stepId, "区域与语言", false, scriptFactories[stepId]));
                    break;
                case "B21-timezone":
                    scriptFactories[stepId] = ctx => context.BuildTimezone(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildTimezone(dryRun: true)));
                    steps.Add(Remote(stepId, "时区", false, scriptFactories[stepId]));
                    break;
                case "B30-w32time":
                    scriptFactories[stepId] = ctx => context.BuildW32Time(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildW32Time(dryRun: true)));
                    steps.Add(Remote(stepId, "时间同步（W32Time）", false, scriptFactories[stepId]));
                    break;
                case "B40-telemetry-registry":
                    scriptFactories[stepId] = ctx => context.BuildPrivacyRegistry(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildPrivacyRegistry(dryRun: true)));
                    steps.Add(Remote(stepId, "隐私与遥测（注册表策略）", false, scriptFactories[stepId]));
                    break;
                case "B41-telemetry-services":
                    scriptFactories[stepId] = ctx => context.BuildPrivacyServices(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildPrivacyServices(dryRun: true)));
                    steps.Add(Remote(stepId, "隐私服务（DiagTrack 等）", false, scriptFactories[stepId]));
                    break;
                case "B50-shell-layout":
                    scriptFactories[stepId] = ctx => context.BuildShell(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildShell(dryRun: true)));
                    steps.Add(Remote(stepId, "开始菜单/任务栏布局", false, scriptFactories[stepId]));
                    break;
                case "B51-default-apps":
                    scriptFactories[stepId] = ctx => context.BuildDefaultApps(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildDefaultApps(dryRun: true)));
                    steps.Add(Remote(stepId, "默认应用关联", false, scriptFactories[stepId]));
                    break;
                case "B60-power":
                    scriptFactories[stepId] = ctx => context.BuildPower(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildPower(dryRun: true)));
                    steps.Add(Remote(stepId, "电源与休眠", false, scriptFactories[stepId]));
                    break;
                case "B70-wu-policies":
                    scriptFactories[stepId] = ctx => context.BuildWuPolicies(ctx.DryRun);
                    probes.Add((stepId, _ => context.BuildWuPolicies(dryRun: true)));
                    steps.Add(Remote(stepId, "Windows Update 策略", false, scriptFactories[stepId]));
                    break;
                case "B71-wu-scan-install":
                    scriptFactories[stepId] = ctx => ctx.DryRun ? ManifestContext.BuildWuScan() : null;
                    steps.Add(Remote(
                        stepId,
                        "Windows Update 扫描（安装需逐项批准，本版本仅扫描）",
                        true,
                        scriptFactories[stepId]));
                    break;
                case "B72-optional-features":
                    scriptFactories[stepId] = ctx => context.BuildFeatures(ctx.DryRun);
                    steps.Add(Remote(stepId, "可选功能", true, scriptFactories[stepId]));
                    break;
                case "B80-software":
                    foreach (var package in set.Software.Packages.Where(static p => p.Enabled != false))
                    {
                        var packageId = "B80-" + package.Id;
                        scriptFactories[packageId] = ctx => ManifestContext.BuildSoftwarePackage(package, ctx.DryRun);
                        steps.Add(Remote(
                            packageId,
                            "软件安装：" + (package.DisplayName ?? package.Id),
                            true,
                            scriptFactories[packageId]));
                    }

                    break;
                case "B81-software-verify":
                    scriptFactories[stepId] = _ => context.BuildSoftwareVerify();
                    steps.Add(Remote(stepId, "软件安装状态校验", false, scriptFactories[stepId]));
                    break;
                case "B85-driver-online":
                    foreach (var driver in set.Drivers.Online.Where(static d => d.Enabled != false))
                    {
                        var driverId = "B85-" + driver.Id;
                        scriptFactories[driverId] = ctx => ManifestContext.BuildDriverOnline(driver, ctx.DryRun);
                        steps.Add(Remote(driverId, "在线驱动：" + driver.Id, true, scriptFactories[driverId]));
                    }

                    break;
                case "B86-driver-offline":
                    foreach (var driver in set.Drivers.Offline?.Drivers.Where(static d => d.Enabled != false) ?? [])
                    {
                        var driverId = "B86-" + driver.Id;
                        scriptFactories[driverId] = ctx => context.BuildDriverOffline(driver, ctx.DryRun);
                        steps.Add(Remote(driverId, "离线驱动：" + driver.Id, true, scriptFactories[driverId]));
                    }

                    break;
                case "B88-oem-inventory":
                    scriptFactories[stepId] = _ => context.BuildOemInventory();
                    steps.Add(Remote(stepId, "OEM 软件清点（只读）", false, scriptFactories[stepId]));
                    break;
                case "B89-oem-uninstall":
                    scriptFactories[stepId] = ctx => context.BuildOemUninstall(ctx.DryRun);
                    steps.Add(Remote(stepId, "OEM 预装卸载（白名单，默认 dry-run）", true, scriptFactories[stepId]));
                    break;
                case "B90-verify":
                    steps.Add(new P4BVerifyStep("B90-verify", executor, journalStore, planId, probes));
                    break;
                case "B91-audit-post":
                    scriptFactories[stepId] = _ => context.BuildSnapshot("B91-audit-post");
                    steps.Add(Remote(stepId, "操作后快照", false, scriptFactories[stepId]));
                    break;
                case "B92-report":
                    steps.Add(new P4BLocalStep(
                        stepId,
                        "生成 JSON/HTML 报告",
                        "读取证据 calls 与步骤日志，输出 report.json / report.html。",
                        (ctx, ct) => BuildReportAsync(ctx, ct)));
                    break;
                case "B93-archive":
                    scriptFactories[stepId] = ctx => P4BScripts.BuildArchive(
                        "C:\\ProgramData\\DesktopOps",
                        "C:\\ProgramData\\DesktopOps\\diagnostics",
                        ctx.DryRun);
                    steps.Add(Remote(stepId, "诊断包归档", false, scriptFactories[stepId]));
                    break;
                case "RB-secedit":
                    steps.Add(RollbackStep(stepId, "secedit", context, set, approvals));
                    break;
                case "RB-region":
                    steps.Add(RollbackStep(stepId, "region", context, set, approvals));
                    break;
                case "RB-time":
                    steps.Add(RollbackStep(stepId, "time", context, set, approvals));
                    break;
                case "RB-w32time":
                    steps.Add(RollbackStep(stepId, "w32time", context, set, approvals));
                    break;
                case "RB-telemetry":
                    steps.Add(RollbackStep(stepId, "telemetry", context, set, approvals));
                    break;
                case "RB-shell":
                    steps.Add(RollbackStep(stepId, "shell", context, set, approvals));
                    break;
                case "RB-apps":
                    steps.Add(RollbackStep(stepId, "apps", context, set, approvals));
                    break;
                case "RB-power":
                    steps.Add(RollbackStep(stepId, "power", context, set, approvals));
                    break;
                case "RB-wu":
                    steps.Add(RollbackStep(stepId, "wu", context, set, approvals));
                    break;
                default:
                    throw new P4BManifestException(
                        "profiles.yaml",
                        "未知步骤标识：" + stepId + "（请在 P4BPlanFactory 中注册）");
            }
        }

        if (steps.Count == 0)
        {
            throw new P4BManifestException("profiles.yaml", "profile 未产生任何步骤：" + profileId);
        }

        return steps;

        P4BRemoteStep Remote(
            string id,
            string displayName,
            bool requiresApproval,
            Func<StepContext, string?> factory)
            => new(
                id,
                displayName,
                null,
                executor,
                factory,
                requiresApproval || ApprovalRequiredPrefixes.Any(
                    prefix => id.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                        || (prefix.EndsWith('-')
                            && id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))),
                approvals);

        P4BRemoteStep RollbackStep(
            string id,
            string kind,
            ManifestContext manifestContext,
            P4BManifestSet manifestSet,
            IReadOnlyCollection<string> approved)
            => new(
                id,
                "回滚：" + kind,
                null,
                executor,
                ctx => manifestContext.BuildRollback(id, kind, ctx.DryRun),
                requiresApproval: false,
                approved);
    }

    private static async Task<StepResult> GenerateSeceditTemplateAsync(
        P4BManifestSet set,
        StepContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            var text = SeceditTemplate.Build(set.SecurityBaseline);
            var directory = context.Data.TryGetValue("templateDir", out var custom)
                && custom is string customPath
                && !string.IsNullOrWhiteSpace(customPath)
                    ? customPath
                    : Path.Combine(DesktopOpsPaths.CreateDefault().RootDirectory, "templates");
            directory = Path.GetFullPath(directory);
            System.IO.Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "secedit-baseline.inf");
            await File.WriteAllTextAsync(
                path,
                text,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken).ConfigureAwait(false);
            var sha = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
            var data = new Dictionary<string, object?>
            {
                ["path"] = path,
                ["sha256"] = sha,
                ["lines"] = text.Split('\n').Length
            };
            return StepResult.Success(
                "B10-secedit-template",
                "模板已生成：" + path + "（SHA256 " + sha[..12] + "…，请人工审阅后批准 B11）",
                data);
        }
        catch (IOException ex)
        {
            return StepResult.Failure("B10-secedit-template", "模板写入失败：" + ex.Message, ex);
        }
    }

    private static Task<StepResult> BuildReportAsync(StepContext context, CancellationToken cancellationToken)
    {
        if (!context.Data.TryGetValue("evidenceDir", out var evidence)
            || evidence is not string evidenceDir
            || string.IsNullOrWhiteSpace(evidenceDir))
        {
            return Task.FromResult(StepResult.Skip(
                "B92-report",
                "未提供证据目录（--evidence）；报告步骤跳过。"));
        }

        context.Data.TryGetValue("profileId", out var profile);
        context.Data.TryGetValue("journalPath", out var journalPath);
        try
        {
            var (jsonPath, htmlPath, model) = P4BReportBuilder.Build(
                evidenceDir,
                context.RunName,
                profile as string ?? "unknown",
                context.Data.TryGetValue("target", out var target) ? target as string ?? "unknown" : "unknown",
                context.DryRun,
                journalPath as string);
            var data = new Dictionary<string, object?>
            {
                ["reportJson"] = jsonPath,
                ["reportHtml"] = htmlPath,
                ["calls"] = model.Summary.Calls,
                ["failedCalls"] = model.Summary.FailedCalls,
                ["diffCount"] = model.Diff.Count
            };
            return Task.FromResult(StepResult.Success(
                "B92-report",
                "报告已生成：" + jsonPath + " ；" + htmlPath,
                data));
        }
        catch (IOException ex)
        {
            return Task.FromResult(StepResult.Failure("B92-report", "报告生成失败：" + ex.Message, ex));
        }
    }

    /// <summary>从清单派生各脚本的构建器（一次解析，多处复用）。</summary>
    private sealed class ManifestContext
    {
        private readonly P4BManifestSet _set;
        private readonly IReadOnlyList<(string Id, string Hive, string Key, string Name)> _registryItems;
        private readonly IReadOnlyList<string> _servicesForSnapshot;
        private readonly IReadOnlyList<string> _featureNames;
        private readonly IReadOnlyList<string> _oemRoots;
        private readonly IReadOnlyList<(string Id, string Hive, string Key)> _regExports;
        private readonly IReadOnlyList<(string Id, string Sub, string Setting)> _backupTimeouts;

        public ManifestContext(P4BManifestSet set)
        {
            _set = set;
            _registryItems = set.Privacy.RegistryValues
                .Select(static item => (
                    item.Id ?? "",
                    item.Hive ?? "",
                    item.Key ?? "",
                    item.Name ?? ""))
                .Concat(set.WindowsUpdate.Policies.Select(static item => (
                    item.Id ?? "",
                    item.Hive ?? "",
                    item.Key ?? "",
                    item.Name ?? "")))
                .Where(static item => item.Item1.Length > 0)
                .ToArray();
            _servicesForSnapshot = set.Privacy.Services
                .Select(static item => item.Name ?? "")
                .Concat(set.WindowsUpdate.Services.Select(static item => item.Name ?? ""))
                .Append("W32Time")
                .Where(static name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _featureNames = set.Features.Features
                .Select(static item => item.Name ?? "")
                .Where(static name => name.Length > 0)
                .ToArray();
            _oemRoots = set.Oem.Detection?.UninstallRoots ?? [];
            _regExports = set.Privacy.RegistryValues
                .Select(static item => (item.Id ?? "", item.Hive ?? "", item.Key ?? ""))
                .Concat(set.WindowsUpdate.Policies.Select(static item => (item.Id ?? "", item.Hive ?? "", item.Key ?? "")))
                .Where(static item => item.Item1.Length > 0)
                .ToArray();
            _backupTimeouts = MapTimeouts(set.Power)
                .Select(static item => (item.Id, item.Sub, item.Setting))
                .ToArray();
        }

        public string BuildSnapshot(string stepId)
            => P4BScripts.BuildSnapshot(
                stepId,
                _registryItems,
                _servicesForSnapshot,
                _featureNames,
                _oemRoots,
                HkcuLayoutKey,
                HkcuLayoutName);

        public string BuildBackup(bool dryRun)
            => P4BScripts.BuildBackupState(
                _regExports,
                _set.Privacy.Services.Select(static item => item.Name ?? "").Where(static name => name.Length > 0),
                _set.WindowsUpdate.Services.Select(static item => item.Name ?? "").Where(static name => name.Length > 0),
                _featureNames,
                _backupTimeouts,
                HkcuLayoutKey,
                HkcuLayoutName,
                dryRun);

        public string BuildSecedit(bool dryRun)
            => P4BScripts.BuildSeceditApply(
                SeceditTemplate.Build(_set.SecurityBaseline),
                SeceditTemplate.Areas,
                SeceditTemplate.BuildChecks(_set.SecurityBaseline),
                dryRun);

        public string BuildRegion(bool dryRun)
            => P4BScripts.BuildRegionApply(
                _set.Region.SystemLocale ?? throw Missing("region.yaml", "systemLocale"),
                _set.Region.UiLanguageOverride ?? throw Missing("region.yaml", "uiLanguageOverride"),
                _set.Region.HomeLocation ?? throw Missing("region.yaml", "homeLocation"),
                _set.Region.UserLanguages,
                dryRun);

        public string BuildTimezone(bool dryRun)
            => P4BScripts.BuildTimezoneApply(
                _set.Time.Timezone ?? throw Missing("time.yaml", "timezone"),
                dryRun);

        public string BuildW32Time(bool dryRun)
            => P4BScripts.BuildW32TimeApply(
                _set.W32Time.ServiceStartup ?? "automatic",
                _set.W32Time.Ntp?.Enabled != false,
                _set.W32Time.Ntp?.Peers ?? [],
                dryRun);

        public string BuildPrivacyRegistry(bool dryRun)
            => P4BScripts.BuildPolicyRegistryApply(
                "B40-telemetry-registry",
                ToPolicyTuples(_set.Privacy.RegistryValues),
                dryRun);

        public string BuildPrivacyServices(bool dryRun)
            => P4BScripts.BuildPolicyServiceApply(
                "B41-telemetry-services",
                _set.Privacy.Services.Select(static item => (item.Name ?? "", item.Startup ?? "")),
                dryRun);

        public string BuildShell(bool dryRun)
        {
            var win10 = _set.ShellLayout.Win10XmlAsset
                ?? throw Missing("shell-layout.yaml", "assets（win10Xml）");
            var win11 = _set.ShellLayout.Win11JsonAsset?.ContentBase64
                ?? Convert.ToBase64String("{}"u8);
            return P4BScripts.BuildShellApply(
                win10.ContentBase64,
                win11,
                HkcuLayoutKey,
                HkcuLayoutName,
                _set.ShellLayout.StartLayout?.ApplyToNewProfiles == true,
                _set.ShellLayout.StartLayout?.Users ?? [],
                dryRun);
        }

        public string BuildDefaultApps(bool dryRun)
        {
            var asset = _set.DefaultApps.XmlAsset ?? throw Missing("default-apps.yaml", "assets");
            var xml = Encoding.UTF8.GetString(Convert.FromBase64String(asset.ContentBase64));
            var tokens = ExtractAssociationTokens(xml);
            return P4BScripts.BuildDefaultAppsApply(asset.ContentBase64, tokens, dryRun);
        }

        public string BuildPower(bool dryRun)
        {
            var schemeName = _set.Power.Scheme ?? "balanced";
            if (!SchemeGuids.TryGetValue(schemeName, out var guid))
            {
                throw Missing("power.yaml", "scheme");
            }

            var timeouts = MapTimeouts(_set.Power);
            var hibernate = string.Equals(_set.Power.Hibernate, "on", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_set.Power.Hibernate, "off", StringComparison.OrdinalIgnoreCase)
                    ? _set.Power.Hibernate!.ToLowerInvariant()
                    : null;
            return P4BScripts.BuildPowerApply(guid, timeouts, hibernate, dryRun);
        }

        public string BuildWuPolicies(bool dryRun)
            => P4BScripts.BuildWuPolicies(
                ToPolicyTuples(_set.WindowsUpdate.Policies),
                _set.WindowsUpdate.Services.Select(static item => (item.Name ?? "", item.Startup ?? "")),
                dryRun);

        public static string BuildWuScan()
            => P4BScripts.BuildWuScan(20);
        public string? BuildFeatures(bool dryRun)
        {
            var items = _set.Features.Features
                .Where(item => dryRun || item.Approved == true)
                .Select(static item => (item.Name ?? "", item.State ?? "disabled"))
                .Where(static item => item.Item1.Length > 0)
                .ToArray();
            return items.Length == 0
                ? null
                : P4BScripts.BuildFeaturesApply(items, dryRun);
        }

        public static string? BuildSoftwarePackage(SoftwarePackage package, bool dryRun)
        {
            if (!dryRun && package.Approved != true)
            {
                return null;
            }

            var source = package.Source ?? throw Missing("software.yaml", "source");
            var installer = package.Installer ?? throw Missing("software.yaml", "installer");
            var verify = package.Verify ?? throw Missing("software.yaml", "verify");
            var sourceKind = string.Equals(source.Type, "http", StringComparison.OrdinalIgnoreCase) ? "url" : "local";
            var fileName = sourceKind == "url"
                ? Path.GetFileName(new Uri(source.Url ?? throw Missing("software.yaml", "source.url")).LocalPath)
                : Path.GetFileName(source.Path ?? "");
            var successCodes = installer.SuccessExitCodes.Count > 0
                ? installer.SuccessExitCodes.ToArray()
                : [0, 3010];
            var payload = new
            {
                id = package.Id,
                source = new
                {
                    kind = sourceKind,
                    path = source.Path,
                    url = source.Url,
                    fileName
                },
                sha256 = package.Sha256,
                installer = new
                {
                    kind = installer.Kind ?? "msi",
                    arguments = installer.SilentArgs ?? string.Empty,
                    successExitCodes = successCodes,
                    timeoutSeconds = (installer.TimeoutMinutes ?? 20) * 60
                },
                verify = new
                {
                    kind = verify.Kind ?? "fileExists",
                    productCode = string.Equals(verify.Kind, "msiProductCode", StringComparison.OrdinalIgnoreCase)
                        ? verify.Value
                        : null,
                    path = verify.Path,
                    minVersion = verify.MinVersion
                }
            };
            return P4BScripts.BuildSoftwareInstall(payload, dryRun);
        }

        public string? BuildSoftwareVerify()
        {
            var packages = _set.Software.Packages
                .Where(static p => p.Enabled != false && p.Verify is not null)
                .Select(static p => (
                    p.Id ?? "",
                    p.Verify!.Kind ?? "fileExists",
                    string.Equals(p.Verify.Kind, "msiProductCode", StringComparison.OrdinalIgnoreCase)
                        ? p.Verify.Value
                        : null,
                    p.Verify.Path))
                .Where(static p => p.Item1.Length > 0)
                .ToArray();
            return packages.Length == 0
                ? null
                : P4BScripts.BuildSoftwareVerify(packages);
        }

        public static string? BuildDriverOnline(OnlineDriverItem driver, bool dryRun)
        {
            if (!dryRun && driver.Approved != true)
            {
                return null;
            }

            var hardwareIds = driver.Match?.HardwareId is { Length: > 0 } id ? new[] { id } : [];
            return P4BScripts.BuildDriverOnline(
                driver.InfPath ?? throw Missing("drivers.yaml", "infPath"),
                hardwareIds,
                deviceClass: null,
                dryRun);
        }

        public string? BuildDriverOffline(OfflineDriverItem driver, bool dryRun)
        {
            if (!dryRun && driver.Approved != true)
            {
                return null;
            }

            var section = _set.Drivers.Offline ?? throw Missing("drivers.yaml", "offline");
            return P4BScripts.BuildDriverOffline(
                section.ImagePath ?? throw Missing("drivers.yaml", "offline.imagePath"),
                driver.InfPath ?? string.Empty,
                dryRun);
        }

        public string BuildOemInventory()
            => P4BScripts.BuildOemInventory(
                _oemRoots,
                _set.Oem.Detection?.VendorPatterns ?? [],
                _set.Oem.Uninstall?.Protected ?? []);

        public string? BuildOemUninstall(bool dryRun)
        {
            var allowlist = _set.Oem.Uninstall?.Allowlist ?? [];
            var items = allowlist
                .Where(item => dryRun || item.Approved == true)
                .Select(static item => (
                    item.DisplayName ?? "",
                    item.Match ?? "exact",
                    item.DisplayName ?? "",
                    item.SilentArgs ?? ""))
                .Where(static item => item.Item1.Length > 0 && item.Item4.Length > 0)
                .ToArray();
            return items.Length == 0
                ? null
                : P4BScripts.BuildOemUninstall(
                    items,
                    _oemRoots,
                    _set.Oem.Detection?.VendorPatterns ?? [],
                    _set.Oem.Uninstall?.Protected ?? [],
                    dryRun);
        }

        public string BuildRollback(string stepId, string kind, bool dryRun)
        {
            var regExports = kind switch
            {
                "telemetry" => _set.Privacy.RegistryValues
                    .Select(static item => (Id: item.Id ?? "", Hive: item.Hive ?? "", Key: item.Key ?? ""))
                    .Where(static entry => entry.Id.Length > 0)
                    .ToArray(),
                "wu" => _set.WindowsUpdate.Policies
                    .Select(static item => (Id: item.Id ?? "", Hive: item.Hive ?? "", Key: item.Key ?? ""))
                    .Where(static entry => entry.Id.Length > 0)
                    .ToArray(),
                _ => []
            };
            var services = kind switch
            {
                "telemetry" => _set.Privacy.Services
                    .Select(static item => item.Name ?? "")
                    .Where(static name => name.Length > 0)
                    .ToArray(),
                "wu" => _set.WindowsUpdate.Services
                    .Select(static item => item.Name ?? "")
                    .Where(static name => name.Length > 0)
                    .ToArray(),
                _ => Array.Empty<string>()
            };
            return P4BScripts.BuildRollback(
                stepId,
                kind,
                regExports,
                services,
                SeceditTemplate.Areas,
                dryRun);
        }

        private static IEnumerable<(string Id, string Sub, string Setting, int Seconds, int Which)> MapTimeouts(PowerManifest power)
        {
            foreach (var item in power.Timeouts)
            {
                var name = item.Setting ?? "";
                if (!TimeoutGuids.TryGetValue(name, out var guids))
                {
                    throw Missing("power.yaml", "timeouts.setting（未知：" + name + "）");
                }

                yield return (name, guids.Sub, guids.Setting, item.Seconds ?? 0, guids.Which);
            }
        }

        private static IEnumerable<(string, string, string, string, string, string)> ToPolicyTuples(
            IEnumerable<PolicyRegistryItem> items)
            => items.Select(static item => (
                item.Id ?? "",
                item.Hive ?? "",
                item.Key ?? "",
                item.Name ?? "",
                item.Type ?? "REG_DWORD",
                item.Value ?? ""));

        private static string[] ExtractAssociationTokens(string xml)
        {
            var tokens = new List<string>();
            foreach (Match match in ExtensionsRegex().Matches(xml))
            {
                if (!tokens.Contains(match.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
                {
                    tokens.Add(match.Groups[1].Value);
                }
            }

            foreach (Match match in ProgIdRegex().Matches(xml))
            {
                if (!tokens.Contains(match.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
                {
                    tokens.Add(match.Groups[1].Value);
                }
            }

            return tokens.Count == 0 ? ["txtfile"] : tokens.Take(8).ToArray();
        }

        private static P4BManifestException Missing(string file, string field)
            => new(file, "缺少必需字段：" + field);
    }

    [GeneratedRegex("Identifier=\"(\\.[^\"]+)\"")]
    private static partial Regex ExtensionsRegex();

    [GeneratedRegex("ProgId=\"([^\"]+)\"")]
    private static partial Regex ProgIdRegex();
}
