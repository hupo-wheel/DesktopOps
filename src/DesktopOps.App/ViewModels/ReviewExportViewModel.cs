using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Registry;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Debloat;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Immunity;
using DesktopOps.Infrastructure.Manifests;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Manifests.P4C;
using DesktopOps.Infrastructure.Oem;
using DesktopOps.Infrastructure.Optimization;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Registry;
using DesktopOps.Infrastructure.Security;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 9 步：生成、审阅、导出与离线注册表注入。</summary>
public sealed partial class ReviewExportViewModel : ObservableObject
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };
    private readonly WizardSession _session;
    private readonly StringResources _strings;
    private readonly DnsPresetStore _dnsPresets;
    private readonly RegistryManifestStore _registryManifests;
    private readonly OfflineRegistryService _registryService;
    private readonly IProcessRunner _processRunner;
    private readonly DeployPlanService _deployPlans;
    private readonly string _deployDirectory;
    private XDocument? _lastDocument;
    private string? _lastFullXml;
    private IReadOnlyList<FirstLogonScriptFile> _lastScripts = [];
    private DebloatManifestSet? _lastDebloatSet;
    private List<OptimizeCatalog> _lastCatalogs = [];
    private OptimizeCatalogSelection? _lastCatalogSelection;
    private IReadOnlyList<FirstLogonCommandSpec> _lastCatalogCommands = [];
    private IReadOnlyList<FirstLogonCommandSpec> _lastOemCommands = [];
    private IReadOnlyList<FirstLogonCommandSpec> _lastImmunityCommands = [];
    private DeployPlanArtifact? _lastDeployPlan;

    [ObservableProperty]
    public partial string PreviewText { get; set; }

    [ObservableProperty]
    public partial bool ShowSecrets { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusOpen))]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity StatusSeverity { get; set; }

    [ObservableProperty]
    public partial string OfflineWindowsDirectory { get; set; }

    [ObservableProperty]
    public partial string HiveScriptText { get; set; }

    [ObservableProperty]
    public partial string HiveStatusMessage { get; set; }

    /// <summary>最终确认后的状态反馈。</summary>
    [ObservableProperty]
    public partial string FinalConfirmStatus { get; set; }

    /// <summary>部署计划（dry-run）状态文案。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeployPlanStatusOpen))]
    public partial string DeployPlanStatus { get; set; }

    /// <summary>部署计划状态栏级别。</summary>
    [ObservableProperty]
    public partial InfoBarSeverity DeployPlanSeverity { get; set; }

    /// <summary>部署计划工件路径。</summary>
    [ObservableProperty]
    public partial string DeployPlanPath { get; set; }

    /// <summary>最近一次生成的部署计划（仅供本页展示）。</summary>
    public DeployPlanArtifact? LastDeployPlan => _lastDeployPlan;

    /// <summary>创建第 9 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="strings">资源文案。</param>
    /// <param name="dnsPresets">DNS 预设清单。</param>
    /// <param name="registryManifests">注册表注入清单。</param>
    /// <param name="registryService">离线注入服务。</param>
    /// <param name="processRunner">进程执行器（用于收紧导出文件权限）。</param>
    /// <param name="deployPlans">部署计划（dry-run）服务。</param>
    /// <param name="deployDirectory">配置包 staging 根目录。</param>
    public ReviewExportViewModel(
        WizardSession session,
        StringResources strings,
        DnsPresetStore dnsPresets,
        RegistryManifestStore registryManifests,
        OfflineRegistryService registryService,
        IProcessRunner processRunner,
        DeployPlanService deployPlans,
        string deployDirectory)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(dnsPresets);
        ArgumentNullException.ThrowIfNull(registryManifests);
        ArgumentNullException.ThrowIfNull(registryService);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(deployPlans);
        ArgumentException.ThrowIfNullOrWhiteSpace(deployDirectory);
        _session = session;
        _strings = strings;
        _dnsPresets = dnsPresets;
        _registryManifests = registryManifests;
        _registryService = registryService;
        _processRunner = processRunner;
        _deployPlans = deployPlans;
        _deployDirectory = deployDirectory;

        PreviewText = string.Empty;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        OfflineWindowsDirectory = string.Empty;
        HiveScriptText = string.Empty;
        HiveStatusMessage = string.Empty;
        FinalConfirmStatus = string.Empty;
        DeployPlanStatus = string.Empty;
        DeployPlanSeverity = InfoBarSeverity.Informational;
        DeployPlanPath = string.Empty;
        ManifestSummary = strings.Format("Review.HiveManifest", registryManifests.ManifestDirectory);
        HiveEnabledSummary = strings.Format(
            "Review.HiveEnabled",
            registryManifests.LoadAll().Count(item => item.Enabled));
        ExportDirectoryHint = strings.Format("Review.ExportHint", deployDirectory);

        var configuration = session.Configuration;
        var account = configuration.Account;
        AccountSummary = strings.Format(
            "Review.AccountSummary",
            account.EffectiveUserName,
            strings.Get(account.AddToAdministrators ? "Review.GroupAdministrators" : "Review.GroupUsers"));
        var device = configuration.DeviceName;
        var deviceName = device.UseRandomName
            ? strings.Get("Review.RandomName")
            : string.IsNullOrWhiteSpace(device.ComputerName)
                ? strings.Get("Review.NotConfigured")
                : device.ComputerName.Trim();
        DeviceSummary = strings.Format("Review.DeviceSummary", deviceName);
        var join = configuration.DomainJoin;
        JoinSummary = join.IsJoinEnabled
            ? strings.Format(
                "Join.SummaryConfigured",
                join.Domain.Trim(),
                join.Mode == DomainJoinMode.OfflineDjoin ? "离线加域（djoin）" : "在线加域（specialize）")
            : strings.Get("Join.SummarySkipped");
        var network = configuration.Network;
        NetworkSummary = network.IsStaticIpEnabled
            ? strings.Format(
                "Review.NetworkSummary",
                network.IpAddress.Trim(),
                network.SubnetMask.Trim(),
                network.Gateway.Trim())
            : strings.Get("Net.SummarySkipped");
        ImageSummary = strings.Format(
            "Review.ImageSummary",
            session.AcquiredImage is null
                ? strings.Get("Review.NotConfigured")
                : session.AcquiredImage.FileName);
        TargetSummary = strings.Format(
            "Review.TargetLine",
            string.IsNullOrWhiteSpace(session.DeployTarget.Summary)
                ? strings.Get("Review.NotConfigured")
                : session.DeployTarget.Summary);
    }

    /// <summary>节点级差异行。</summary>
    public ObservableCollection<string> DiffLines { get; } = [];

    /// <summary>执行计划行。</summary>
    public ObservableCollection<string> PlanLines { get; } = [];

    /// <summary>优化计划行（首登执行阶段）。</summary>
    public ObservableCollection<string> OptimizationLines { get; } = [];

    /// <summary>部署计划（dry-run）步骤行。</summary>
    public ObservableCollection<string> DeployPlanLines { get; } = [];

    /// <summary>状态栏是否打开。</summary>
    public bool IsStatusOpen => StatusMessage.Length > 0;

    /// <summary>部署计划状态栏是否打开。</summary>
    public bool IsDeployPlanStatusOpen => DeployPlanStatus.Length > 0;

    /// <summary>账户摘要。</summary>
    public string AccountSummary { get; }

    /// <summary>计算机名摘要。</summary>
    public string DeviceSummary { get; }

    /// <summary>加域摘要。</summary>
    public string JoinSummary { get; }

    /// <summary>网络摘要。</summary>
    public string NetworkSummary { get; }

    /// <summary>镜像摘要。</summary>
    public string ImageSummary { get; }

    /// <summary>目标与分区摘要。</summary>
    public string TargetSummary { get; }

    /// <summary>注入清单路径摘要。</summary>
    public string ManifestSummary { get; }

    /// <summary>已启用注入项数量摘要。</summary>
    public string HiveEnabledSummary { get; }

    /// <summary>导出目录提示。</summary>
    public string ExportDirectoryHint { get; }

    /// <summary>生成预览、差异与计划。</summary>
    /// <returns>是否生成成功。</returns>
    public bool Generate()
    {
        OptimizationSelectionMaterializer.EnsureMaterialized(_session, AppContext.BaseDirectory);
        var configuration = _session.Configuration;
        if (_session.IsServerImage)
        {
            // 服务器镜像不创建新用户：固定使用内置 Administrator。
            configuration.Account.UserName = string.Empty;
            configuration.Account.AddToAdministrators = true;
        }

        var issues = UnattendValidator.Validate(configuration, _dnsPresets.GetPresets());
        if (issues.Count > 0)
        {
            PreviewText = string.Empty;
            DiffLines.Clear();
            PlanLines.Clear();
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Get("Review.ValidationFailed")
                + string.Join(" ", issues.Select(issue => _strings.Get(issue.ResourceKey)));
            return false;
        }

        if (_session.IsServerImage && !string.IsNullOrEmpty(configuration.Account.Password))
        {
            var passwordIssues = WindowsPasswordComplexity.Validate(
                configuration.Account.Password,
                configuration.Account.EffectiveUserName);
            if (passwordIssues.Count > 0)
            {
                PreviewText = string.Empty;
                DiffLines.Clear();
                PlanLines.Clear();
                StatusSeverity = InfoBarSeverity.Error;
                StatusMessage = "密码不符合 Windows 密码复杂度要求：" + string.Join("；", passwordIssues) + "。";
                return false;
            }
        }

        var servers = ResolveDnsServers();
        IReadOnlyList<FirstLogonCommandSpec>? debloatCommands;
        IReadOnlyList<FirstLogonCommandSpec> catalogCommands;
        IReadOnlyList<FirstLogonCommandSpec> oemCommands;
        IReadOnlyList<FirstLogonCommandSpec> immunityCommands;
        UnattendBuildResult built;
        XDocument document;
        _lastScripts = [];
        try
        {
            debloatCommands = BuildDebloatCommands();
            catalogCommands = BuildCatalogCommands();
            oemCommands = BuildOemCommands();
            immunityCommands = BuildImmunityCommands();
            var heavyCommands = MergeFirstLogonCommands(
                debloatCommands,
                catalogCommands,
                oemCommands,
                immunityCommands);
            var postLogon = PostLogonScriptBuilder.Build(heavyCommands);
            IReadOnlyList<FirstLogonCommandSpec>? firstLogon = postLogon.RegisterCommand is null
                ? null
                : [postLogon.RegisterCommand];
            built = UnattendBuilder.BuildWithScripts(
                new UnattendBuildInput(configuration, servers, firstLogon, postLogon.Scripts));
            document = built.Document;
            _lastScripts = built.Scripts;
        }
        catch (DebloatManifestException exception)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("Review.DebloatInvalid", exception.Message);
            return false;
        }
        catch (OptimizeCatalogException exception)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("Review.OptimizeCatalogInvalid", exception.Message);
            return false;
        }
        catch (OemBrandException exception)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("Review.OemInvalid", exception.Message);
            return false;
        }
        catch (ImmunityCatalogException exception)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("Review.ImmunityInvalid", exception.Message);
            return false;
        }
        catch (InvalidOperationException exception)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = exception.Message;
            return false;
        }

        _lastDocument = document;
        _lastFullXml = document.ToString();
        var baseline = _session.LastGeneratedXml is null
            ? null
            : XDocument.Parse(_session.LastGeneratedXml);
        var changes = UnattendDiff.Compare(baseline, document);
        DiffLines.Clear();
        foreach (var change in changes)
        {
            DiffLines.Add(FormatChange(change));
        }

        _session.LastGeneratedXml = _lastFullXml;
        _session.LastGeneratedScripts = _lastScripts;
        PreviewText = BuildPreview(document);
        PlanLines.Clear();
        foreach (var item in InjectionPlanBuilder.Build(configuration, servers))
        {
            PlanLines.Add(item.ResourceKey is null
                ? item.Detail
                : _strings.Get(item.ResourceKey) + " - " + item.Detail);
        }

        BuildOptimizationLines(debloatCommands, catalogCommands, oemCommands, immunityCommands);

        StatusSeverity = InfoBarSeverity.Success;
        StatusMessage = _strings.Get("Review.StatusReady");
        return true;
    }

    /// <summary>导出配置包并收紧 XML 权限。</summary>
    /// <returns>是否导出成功。</returns>
    public async Task<bool> ExportAsync()
    {
        if (_lastDocument is null && !Generate())
        {
            return false;
        }

        if (_lastFullXml is null)
        {
            return false;
        }

        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var directory = Path.Combine(_deployDirectory, stamp);
            Directory.CreateDirectory(directory);
            var xmlPath = Path.Combine(directory, "unattend.xml");
            await File.WriteAllTextAsync(xmlPath, _lastFullXml, new UTF8Encoding(false), CancellationToken.None)
                .ConfigureAwait(true);
            if (_lastScripts.Count > 0)
            {
                var scriptsDirectory = Path.Combine(directory, "scripts");
                Directory.CreateDirectory(scriptsDirectory);
                foreach (var script in _lastScripts)
                {
                    await File.WriteAllTextAsync(
                        Path.Combine(scriptsDirectory, script.FileName),
                        script.Content,
                        new UTF8Encoding(true),
                        CancellationToken.None).ConfigureAwait(true);
                }
            }
            await File.WriteAllTextAsync(
                Path.Combine(directory, "preview.diff.txt"),
                string.Join("\r\n", DiffLines),
                CancellationToken.None).ConfigureAwait(true);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "generation-report.json"),
                BuildReportJson(),
                new UTF8Encoding(false),
                CancellationToken.None).ConfigureAwait(true);
            await FilePermissionLocker
                .TryRestrictToAdministratorsAsync(_processRunner, xmlPath, CancellationToken.None)
                .ConfigureAwait(true);

            IReadOnlyList<DebloatPhaseScript> optimizationPhases = _lastDebloatSet is null
                ? []
                : DebloatScriptBuilder.BuildPhases(_lastDebloatSet, dryRun: false);
            if (optimizationPhases.Count > 0)
            {
                var optimizationDirectory = Path.Combine(directory, "optimization");
                Directory.CreateDirectory(optimizationDirectory);
                foreach (var phase in optimizationPhases)
                {
                    await File.WriteAllTextAsync(
                        Path.Combine(optimizationDirectory, phase.StepId + ".ps1"),
                        phase.Script,
                        new UTF8Encoding(false),
                        CancellationToken.None).ConfigureAwait(true);
                }

                var plan = optimizationPhases.Select(phase => new
                {
                    phase.StepId,
                    phase.RebootRequired
                });
                await File.WriteAllTextAsync(
                    Path.Combine(optimizationDirectory, "optimization-plan.json"),
                    JsonSerializer.Serialize(plan, ReportJsonOptions),
                    new UTF8Encoding(false),
                    CancellationToken.None).ConfigureAwait(true);
            }

            if (_lastCatalogs.Count > 0
                && _lastCatalogSelection is { IsEmpty: false }
                && _lastCatalogCommands.Count > 0)
            {
                var optimizationDirectory = Path.Combine(directory, "optimization");
                Directory.CreateDirectory(optimizationDirectory);
                await File.WriteAllTextAsync(
                    Path.Combine(optimizationDirectory, "optimize.ps1"),
                    OptimizeScriptBuilder.BuildScript(
                        _lastCatalogs,
                        _lastCatalogSelection,
                        "optimize",
                        OptimizeGpoMap.LoadDefault(AppContext.BaseDirectory)),
                    new UTF8Encoding(false),
                    CancellationToken.None).ConfigureAwait(true);
            }

            StatusSeverity = InfoBarSeverity.Success;
            StatusMessage = _strings.Format("Review.Exported", directory);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("Review.ExportFailed", exception.Message);
            return false;
        }
    }

    /// <summary>构造最终确认窗口的待执行项目清单（来自当前会话与优化计划）。</summary>
    /// <returns>逐行项目清单。</returns>
    public async Task<IReadOnlyList<string>> BuildFinalConfirmItemsAsync(CancellationToken cancellationToken = default)
    {
        var target = _session.DeployTarget.Summary;
        var items = new List<string>
        {
            _strings.Format(
                "Review.FinalItemTarget",
                string.IsNullOrWhiteSpace(target) ? _strings.Get("Review.NotConfigured") : target),
            _strings.Format(
                "Review.FinalItemImage",
                _session.AcquiredImage?.FileName ?? _strings.Get("Review.NotConfigured"))
        };

        if (_session.SelectedIndex is { } index)
        {
            items.Add(_strings.Format("Review.FinalItemIndex", index.Index, index.Name));
        }

        items.Add(_strings.Get("Review.FinalItemFormat"));
        items.Add(_strings.Get("Review.FinalItemApply"));
        items.Add(_strings.Get("Review.FinalItemUnattend"));

        IReadOnlyList<DebloatPhaseScript> phases = _lastDebloatSet is null
            ? []
            : DebloatScriptBuilder.BuildPhases(_lastDebloatSet, dryRun: false);
        items.Add(phases.Count == 0
            ? _strings.Get("Review.FinalItemOptimizeNone")
            : _strings.Format(
                "Review.FinalItemOptimize",
                phases.Count,
                phases.Count(phase => phase.RebootRequired)));
        items.Add(await BuildPostInstallSoftwareItemAsync(cancellationToken).ConfigureAwait(false));
        return items;
    }

    /// <summary>构造“重装后自动软件”最终确认条目（未选择时明确说明首登仍会打开软件页但不会自动安装）。</summary>
    private async Task<string> BuildPostInstallSoftwareItemAsync(CancellationToken cancellationToken)
    {
        var selection = _session.SoftwareSelection;
        if (selection is null || selection.Count == 0)
        {
            return "重装后自动软件：未选择（首登后仍会自动打开软件安装页，不会自动安装任何软件）";
        }

        var names = await PostInstallSoftwareViewModel.ResolveDisplayNamesAsync(selection, cancellationToken).ConfigureAwait(false);
        var shown = names.Count <= 8
            ? string.Join("、", names)
            : string.Join("、", names.Take(8)) + " 等";
        return $"重装后自动软件：{selection.Count} 项（{shown}）；DesktopOps 将复制安装程序到新系统，首登后自动打开软件安装页，再次确认后开始安装";
    }

    /// <summary>生成部署计划（dry-run）：零写盘，只输出执行链预演与工件。</summary>
    /// <returns>是否生成成功且无阻断。</returns>
    public async Task<bool> GenerateDeployPlanAsync()
    {
        DeployPlanLines.Clear();
        _lastDeployPlan = null;
        DeployPlanPath = string.Empty;
        DeployPlanSeverity = InfoBarSeverity.Informational;
        DeployPlanStatus = _strings.Get("Review.DeployChainRunning");
        try
        {
            var result = await _deployPlans.GenerateAsync(CancellationToken.None).ConfigureAwait(true);
            _lastDeployPlan = result.Artifact;
            foreach (var step in result.Artifact.Steps)
            {
                DeployPlanLines.Add("[" + step.Outcome + "] " + step.StepId + " " + step.Title);
                DeployPlanLines.Add("    " + step.CommandLine);
                if (!string.IsNullOrWhiteSpace(step.Message))
                {
                    DeployPlanLines.Add("    " + step.Message);
                }
            }

            if (result.Artifact.Blocked)
            {
                foreach (var reason in result.Artifact.BlockedReasons)
                {
                    DeployPlanLines.Add("阻断：" + reason);
                }

                DeployPlanSeverity = InfoBarSeverity.Warning;
                DeployPlanStatus = _strings.Format(
                    "Review.DeployChainBlocked",
                    result.Artifact.BlockedReasons.Count);
            }
            else
            {
                DeployPlanSeverity = InfoBarSeverity.Success;
                DeployPlanStatus = _strings.Get("Review.DeployChainReady");
            }

            DeployPlanPath = _strings.Format("Review.DeployChainPath", result.ArtifactPath);
            return !result.Artifact.Blocked;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or P4CManifestException
                or ArgumentException
                or IOException
                or UnauthorizedAccessException)
        {
            DeployPlanSeverity = InfoBarSeverity.Error;
            DeployPlanStatus = _strings.Format("Review.DeployChainFailed", exception.Message);
            return false;
        }
    }

    /// <summary>记录用户已通过最终确认，并生成部署计划（dry-run）。</summary>
    /// <returns>是否生成成功且无阻断。</returns>
    public async Task<bool> ReportFinalConfirmedAsync()
    {
        FinalConfirmStatus = _strings.Get("Review.FinalConfirmedPlanRunning");
        var ready = await GenerateDeployPlanAsync().ConfigureAwait(true);
        FinalConfirmStatus = _strings.Get(
            ready ? "Review.FinalConfirmedPlan" : "Review.FinalConfirmedPlanBlocked");
        return ready;
    }

    /// <summary>生成注入脚本（干跑，不写入）。</summary>
    /// <returns>脚本文本；不可用时为空。</returns>
    public string BuildHiveDryRunScript()
    {
        var items = EnabledRegistryItems();
        if (items.Count == 0)
        {
            HiveStatusMessage = _strings.Get("Review.HiveNoItems");
            HiveScriptText = string.Empty;
            return string.Empty;
        }

        if (!Directory.Exists(OfflineWindowsDirectory))
        {
            HiveStatusMessage = _strings.Get("Review.HiveMissingDir");
            HiveScriptText = string.Empty;
            return string.Empty;
        }

        var script = RegistryCommands.BuildScript(
            Path.GetFullPath(OfflineWindowsDirectory),
            items);
        HiveScriptText = script;
        HiveStatusMessage = _strings.Get("Review.HiveDryRunDone");
        return script;
    }

    /// <summary>立即执行离线注入（调用方须已二次确认）。</summary>
    /// <returns>是否全部成功。</returns>
    public async Task<bool> ExecuteHiveAsync()
    {
        var items = EnabledRegistryItems();
        if (items.Count == 0)
        {
            HiveStatusMessage = _strings.Get("Review.HiveNoItems");
            return false;
        }

        if (!Directory.Exists(OfflineWindowsDirectory))
        {
            HiveStatusMessage = _strings.Get("Review.HiveMissingDir");
            return false;
        }

        try
        {
            var result = await _registryService.ApplyAsync(
                OfflineWindowsDirectory,
                items,
                new OfflineRegistryOptions(DryRun: false, AllowMutating: true),
                CancellationToken.None).ConfigureAwait(true);
            HiveScriptText = result.ScriptText;
            if (result.Succeeded)
            {
                var succeeded = result.Values.Count(value => value.Succeeded);
                var failed = result.Values.Count(value => !value.Succeeded);
                HiveStatusMessage = _strings.Format(
                    "Review.HiveExecuted",
                    succeeded,
                    failed,
                    result.BackupDirectory ?? "-");
            }
            else
            {
                HiveStatusMessage = _strings.Format("Review.HiveFailed", result.Message);
            }

            return result.Succeeded;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException)
        {
            HiveStatusMessage = _strings.Format("Review.HiveFailed", exception.Message);
            return false;
        }
    }

    partial void OnShowSecretsChanged(bool value)
    {
        if (_lastDocument is not null)
        {
            PreviewText = BuildPreview(_lastDocument);
        }
    }

    private List<RegistryValueSpec> EnabledRegistryItems()
        => _registryManifests.LoadAll().Where(item => item.Enabled).ToList();

    private IReadOnlyList<string>? ResolveDnsServers()
    {
        var network = _session.Configuration.Network;
        return network.DnsSource switch
        {
            DnsSourceMode.Preset
                => UnattendValidator.ResolvePresetServers(network.DnsPresetId, _dnsPresets.GetPresets()),
            DnsSourceMode.Custom
                => NetworkAddressing.TryParseDnsList(network.CustomDnsServers, out var servers)
                    ? servers
                    : null,
            _ => null
        };
    }

    private IReadOnlyList<FirstLogonCommandSpec>? BuildDebloatCommands()
    {
        _lastDebloatSet = null;

        // Windows 7 无法执行基于 8.1+ 的优化设置（AppX/注册表/计划任务/Defender 策略），一律从首登命令中删除。
        if (_session.ImageOs?.IsWin7 == true)
        {
            return null;
        }

        var directory = Path.Combine(AppContext.BaseDirectory, "manifests", "debloat");
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var set = DebloatManifestLoader.Load(directory);
        var defaults = OptimizeDefaultsMap.LoadDefault(AppContext.BaseDirectory);
        var selection = OptimizationDefaultSelectionResolver.ResolveDebloatSelection(
            _session.Optimization.Selection,
            _session.Optimization.DebloatConfigured,
            set,
            defaults);
        var effective = DebloatCatalog.Apply(set, selection);
        var commands = DebloatScriptBuilder.BuildFirstLogonCommands(effective);
        _lastDebloatSet = effective;
        return commands.Count > 0 ? commands : null;
    }

    private IReadOnlyList<FirstLogonCommandSpec> BuildCatalogCommands()
    {
        _lastCatalogs = [];
        _lastCatalogSelection = null;
        _lastCatalogCommands = [];
        if (_session.ImageOs?.IsWin7 == true)
        {
            return [];
        }

        var directory = Path.Combine(AppContext.BaseDirectory, "manifests", "optimize");
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var catalogs = OptimizeCatalogLoader.LoadDirectory(directory).ToList();
        var mergeMap = OptimizeMergeMap.LoadDefault(AppContext.BaseDirectory);
        var applicability = OptimizeApplicabilityMap.LoadDefault(AppContext.BaseDirectory);
        var defaults = OptimizeDefaultsMap.LoadDefault(AppContext.BaseDirectory);
        var taxonomy = OptimizeTaxonomyMap.LoadDefault(AppContext.BaseDirectory);
        var selection = OptimizationDefaultSelectionResolver.ResolveCatalogSelection(
            _session.Optimization.CatalogSelection,
            _session.Optimization.CatalogConfigured,
            catalogs,
            defaults,
            mergeMap,
            applicability,
            taxonomy,
            _session.ImageOs);
        _session.Optimization.CatalogSelection = selection;
        _session.Optimization.CatalogConfigured = true;
        _lastCatalogs = catalogs;
        if (selection.IsEmpty)
        {
            _lastCatalogSelection = selection;
            return [];
        }

        var normalized = OptimizeConsistencyAudit.FilterSelection(
            catalogs,
            mergeMap.Normalize(selection),
            mergeMap,
            applicability,
            _session.ImageOs);
        var commands = OptimizeScriptBuilder.BuildFirstLogonCommands(
            catalogs,
            normalized,
            "optimize",
            OptimizeGpoMap.LoadDefault(AppContext.BaseDirectory),
            mergeMap);
        _lastCatalogSelection = normalized;
        _lastCatalogCommands = commands;
        return commands;
    }

    private IReadOnlyList<FirstLogonCommandSpec> BuildOemCommands()
    {
        _lastOemCommands = [];
        if (_session.ImageOs?.IsWin7 == true || !_session.Optimization.OemEnabled)
        {
            return [];
        }

        var manifestPath = Path.Combine(AppContext.BaseDirectory, "manifests", "oem", "oem-brands.yaml");
        if (!File.Exists(manifestPath))
        {
            return [];
        }

        var manifest = OemBrandLoader.Load(manifestPath);
        var assetsDirectory = Path.Combine(AppContext.BaseDirectory, "assets", "oem");
        var commands = OemScriptBuilder.BuildFirstLogonCommands(manifest, assetsDirectory, "oem");
        _lastOemCommands = commands;
        return commands;
    }

    private IReadOnlyList<FirstLogonCommandSpec> BuildImmunityCommands()
    {
        _lastImmunityCommands = [];
        if (_session.ImageOs?.IsWin7 == true || !_session.Optimization.ImmunityEnabled)
        {
            return [];
        }

        var manifestPath = Path.Combine(
            AppContext.BaseDirectory, "manifests", "immunity", "rogue-immunity.yaml");
        if (!File.Exists(manifestPath))
        {
            return [];
        }

        var catalog = ImmunityCatalogLoader.Load(manifestPath);
        var commands = ImmunityScriptBuilder.BuildFirstLogonCommands(catalog, "immunity");
        _lastImmunityCommands = commands;
        return commands;
    }

    private static IReadOnlyList<FirstLogonCommandSpec>? MergeFirstLogonCommands(
        IReadOnlyList<FirstLogonCommandSpec>? debloatCommands,
        IReadOnlyList<FirstLogonCommandSpec> catalogCommands,
        IReadOnlyList<FirstLogonCommandSpec> oemCommands,
        IReadOnlyList<FirstLogonCommandSpec> immunityCommands)
    {
        if (catalogCommands.Count == 0 && oemCommands.Count == 0 && immunityCommands.Count == 0)
        {
            return debloatCommands;
        }

        var merged = new List<FirstLogonCommandSpec>(
            catalogCommands.Count + oemCommands.Count + immunityCommands.Count);
        merged.AddRange(oemCommands);
        merged.AddRange(immunityCommands);
        merged.AddRange(catalogCommands);
        if (debloatCommands is not null)
        {
            merged.AddRange(debloatCommands);
        }

        return merged;
    }

    private void BuildOptimizationLines(
        IReadOnlyList<FirstLogonCommandSpec>? debloatCommands,
        IReadOnlyList<FirstLogonCommandSpec> catalogCommands,
        IReadOnlyList<FirstLogonCommandSpec> oemCommands,
        IReadOnlyList<FirstLogonCommandSpec> immunityCommands)
    {
        OptimizationLines.Clear();
        if (debloatCommands is { Count: > 0 })
        {
            OptimizationLines.Add(_strings.Format("Review.DebloatPlan", debloatCommands.Count));
        }

        if (catalogCommands.Count > 0 && _lastCatalogSelection is { } catalogSelection)
        {
            OptimizationLines.Add(_strings.Format(
                "Review.DismppPlan",
                catalogSelection.EnabledItems.Count,
                catalogSelection.ComboOptions.Count,
                catalogCommands.Count));
        }

        if (oemCommands.Count > 0)
        {
            OptimizationLines.Add(_strings.Format("Review.OemPlan", oemCommands.Count));
        }

        if (immunityCommands.Count > 0)
        {
            OptimizationLines.Add(_strings.Format("Review.ImmunityPlan", immunityCommands.Count));
        }

        IReadOnlyList<DebloatPhaseScript> phases = _lastDebloatSet is null
            ? []
            : DebloatScriptBuilder.BuildPhases(_lastDebloatSet, dryRun: false);
        if (phases.Count > 0)
        {
            OptimizationLines.Add(_strings.Format("Review.OptimizePhases", phases.Count));
            foreach (var phase in phases)
            {
                OptimizationLines.Add(_strings.Format(
                    "Review.OptimizePhaseLine",
                    phase.StepId,
                    _strings.Get(phase.RebootRequired ? "Review.RebootYes" : "Review.RebootNo")));
            }
        }

        if (OptimizationLines.Count == 0)
        {
            OptimizationLines.Add(_strings.Get(
                _session.ImageOs?.IsWin7 == true ? "Review.OptimizeWin7Skipped" : "Review.OptimizeNone"));
        }
    }

    private string BuildPreview(XDocument document)
    {
        if (ShowSecrets)
        {
            return document.ToString();
        }

        var clone = new XDocument(document);
        if (clone.Root is null)
        {
            return clone.ToString();
        }

        var ns = clone.Root.Name.Namespace;
        foreach (var element in clone.Descendants(ns + "Value"))
        {
            if (string.Equals(element.Parent?.Name.LocalName, "Password", StringComparison.Ordinal))
            {
                element.Value = "******";
            }
        }

        foreach (var element in clone.Descendants(ns + "Password"))
        {
            if (!element.HasElements)
            {
                element.Value = "******";
            }
        }

        return clone.ToString();
    }

    private string FormatChange(UnattendChange change)
    {
        var kind = change.Kind switch
        {
            UnattendChangeKind.NodeAdded => _strings.Get("Review.DiffAdded"),
            UnattendChangeKind.NodeRemoved => _strings.Get("Review.DiffRemoved"),
            _ => _strings.Get("Review.DiffChanged")
        };
        return change.Kind == UnattendChangeKind.FieldChanged
            ? kind + ": " + change.Path + " (" + change.OldValue + " -> " + change.NewValue + ")"
            : kind + ": " + change.Path;
    }

    private string BuildReportJson()
    {
        var configuration = _session.Configuration;
        var report = new
        {
            generatedAt = DateTimeOffset.Now,
            image = _session.AcquiredImage?.FileName,
            imageIndex = _session.SelectedIndex?.Index,
            account = new
            {
                user = configuration.Account.EffectiveUserName,
                addToAdministrators = configuration.Account.AddToAdministrators
            },
            device = new
            {
                computerName = configuration.DeviceName.EffectiveComputerName,
                randomName = configuration.DeviceName.UseRandomName
            },
            domainJoin = new
            {
                enabled = configuration.DomainJoin.IsJoinEnabled,
                mode = configuration.DomainJoin.Mode.ToString(),
                domain = configuration.DomainJoin.Domain,
                ou = configuration.DomainJoin.OuPath
            },
            network = new
            {
                staticIp = configuration.Network.IsStaticIpEnabled,
                mac = NetworkAddressing.NormalizeMac(configuration.Network.MacAddress),
                ip = configuration.Network.IpAddress,
                mask = configuration.Network.SubnetMask,
                gateway = configuration.Network.Gateway,
                dnsSource = configuration.Network.DnsSource.ToString(),
                dnsPreset = configuration.Network.DnsPresetId
            },
            plan = PlanLines.ToArray(),
            secretsRedacted = true
        };
        return JsonSerializer.Serialize(report, ReportJsonOptions);
    }
}
