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
using DesktopOps.Infrastructure.Manifests;
using DesktopOps.Infrastructure.Manifests.Debloat;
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
    private readonly string _deployDirectory;
    private XDocument? _lastDocument;
    private string? _lastFullXml;
    private DebloatManifestSet? _lastDebloatSet;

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

    /// <summary>创建第 9 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="strings">资源文案。</param>
    /// <param name="dnsPresets">DNS 预设清单。</param>
    /// <param name="registryManifests">注册表注入清单。</param>
    /// <param name="registryService">离线注入服务。</param>
    /// <param name="processRunner">进程执行器（用于收紧导出文件权限）。</param>
    /// <param name="deployDirectory">配置包 staging 根目录。</param>
    public ReviewExportViewModel(
        WizardSession session,
        StringResources strings,
        DnsPresetStore dnsPresets,
        RegistryManifestStore registryManifests,
        OfflineRegistryService registryService,
        IProcessRunner processRunner,
        string deployDirectory)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(dnsPresets);
        ArgumentNullException.ThrowIfNull(registryManifests);
        ArgumentNullException.ThrowIfNull(registryService);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentException.ThrowIfNullOrWhiteSpace(deployDirectory);
        _session = session;
        _strings = strings;
        _dnsPresets = dnsPresets;
        _registryManifests = registryManifests;
        _registryService = registryService;
        _processRunner = processRunner;
        _deployDirectory = deployDirectory;

        PreviewText = string.Empty;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        OfflineWindowsDirectory = string.Empty;
        HiveScriptText = string.Empty;
        HiveStatusMessage = string.Empty;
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
                join.Mode == DomainJoinMode.OfflineDjoin ? "djoin / requestODJ" : "specialize / UnattendedJoin")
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

    /// <summary>状态栏是否打开。</summary>
    public bool IsStatusOpen => StatusMessage.Length > 0;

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
        var configuration = _session.Configuration;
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

        var servers = ResolveDnsServers();
        IReadOnlyList<FirstLogonCommandSpec>? debloatCommands;
        XDocument document;
        try
        {
            debloatCommands = BuildDebloatCommands();
            document = UnattendBuilder.Build(
                new UnattendBuildInput(configuration, servers, debloatCommands));
        }
        catch (DebloatManifestException exception)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("Review.DebloatInvalid", exception.Message);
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
        PreviewText = BuildPreview(document);
        PlanLines.Clear();
        foreach (var item in InjectionPlanBuilder.Build(configuration, servers))
        {
            PlanLines.Add(item.ResourceKey is null
                ? item.Detail
                : _strings.Get(item.ResourceKey) + " - " + item.Detail);
        }

        BuildOptimizationLines(debloatCommands);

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
        var directory = Path.Combine(AppContext.BaseDirectory, "manifests", "debloat");
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var set = DebloatManifestLoader.Load(directory);
        var effective = _session.Optimization.Selection is { } selection
            ? DebloatCatalog.Apply(set, selection)
            : set;
        var commands = DebloatScriptBuilder.BuildFirstLogonCommands(effective);
        _lastDebloatSet = effective;
        return commands.Count > 0 ? commands : null;
    }

    private void BuildOptimizationLines(IReadOnlyList<FirstLogonCommandSpec>? debloatCommands)
    {
        OptimizationLines.Clear();
        IReadOnlyList<DebloatPhaseScript> phases = _lastDebloatSet is null
            ? []
            : DebloatScriptBuilder.BuildPhases(_lastDebloatSet, dryRun: false);
        if (phases.Count == 0)
        {
            OptimizationLines.Add(_strings.Get("Review.OptimizeNone"));
            return;
        }

        if (debloatCommands is { Count: > 0 })
        {
            OptimizationLines.Add(_strings.Format("Review.DebloatPlan", debloatCommands.Count));
        }

        OptimizationLines.Add(_strings.Format("Review.OptimizePhases", phases.Count));
        foreach (var phase in phases)
        {
            OptimizationLines.Add(_strings.Format(
                "Review.OptimizePhaseLine",
                phase.StepId,
                _strings.Get(phase.RebootRequired ? "Review.RebootYes" : "Review.RebootNo")));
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
