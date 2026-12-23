using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.NetworkInformation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Network;
using DesktopOps.Core.Settings;
using DesktopOps.Core.Unattend;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>DNS 来源选项。</summary>
/// <param name="Id">标识。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="IsCustom">是否自定义。</param>
/// <param name="IsAutomatic">是否 DHCP 自动获取。</param>
/// <param name="IsStatic">是否固定地址。</param>
/// <param name="Primary">首选地址。</param>
/// <param name="Secondary">备选地址。</param>
public sealed record DnsOption(
    string Id,
    string DisplayName,
    bool IsCustom,
    bool IsAutomatic,
    bool IsStatic,
    string? Primary,
    string? Secondary);

/// <summary>检测到的网卡。</summary>
/// <param name="Description">描述。</param>
/// <param name="Mac">规范化 MAC。</param>
public sealed record AdapterOption(string Description, string Mac)
{
    /// <summary>下拉显示文本。</summary>
    public string DisplayText => Description + " (" + Mac + ")";
}

/// <summary>向导第 7 步：可选静态 IP 与 DNS。</summary>
public sealed partial class NetworkConfigStepViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly NetworkConfig _network;
    private readonly WizardMode _mode;
    private bool _loading;

    [ObservableProperty]
    public partial bool IsStaticIpEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial string MacAddress { get; set; }

    [ObservableProperty]
    public partial string IpAddress { get; set; }

    [ObservableProperty]
    public partial string SubnetMask { get; set; }

    [ObservableProperty]
    public partial string Gateway { get; set; }

    [ObservableProperty]
    public partial DnsOption? SelectedDnsOption { get; set; }

    [ObservableProperty]
    public partial string PrimaryDns { get; set; }

    [ObservableProperty]
    public partial string SecondaryDns { get; set; }

    [ObservableProperty]
    public partial AdapterOption? SelectedAdapter { get; set; }

    [ObservableProperty]
    public partial string DetectMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMacError))]
    public partial string MacError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIpError))]
    public partial string IpError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMaskError))]
    public partial string MaskError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGatewayError))]
    public partial string GatewayError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDnsError))]
    public partial string DnsError { get; set; }

    /// <summary>创建第 7 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="strings">资源文案。</param>
    /// <param name="settings">持久化设置。</param>
    /// <param name="dnsPresets">DNS 预设清单。</param>
    public NetworkConfigStepViewModel(
        WizardSession session,
        StringResources strings,
        SettingsService settings,
        DesktopOps.Infrastructure.Manifests.DnsPresetStore dnsPresets)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(dnsPresets);
        _strings = strings;
        _network = session.Configuration.Network;
        _mode = settings.WizardMode;
        BuildDnsOptions(dnsPresets.GetPresets());

        _loading = true;
        IsStaticIpEnabled = _network.IsStaticIpEnabled;
        MacAddress = _network.MacAddress;
        IpAddress = _network.IpAddress;
        SubnetMask = _network.SubnetMask;
        Gateway = _network.Gateway;
        SelectedDnsOption = ResolveInitialOption();
        var customServers = _network.CustomDnsServers.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var option = SelectedDnsOption;
        PrimaryDns = option?.IsCustom == true
            ? customServers.ElementAtOrDefault(0) ?? string.Empty
            : option?.Primary ?? string.Empty;
        SecondaryDns = option?.IsCustom == true
            ? customServers.ElementAtOrDefault(1) ?? string.Empty
            : option?.Secondary ?? string.Empty;
        DetectMessage = string.Empty;
        MacError = string.Empty;
        IpError = string.Empty;
        MaskError = string.Empty;
        GatewayError = string.Empty;
        DnsError = string.Empty;
        _loading = false;
        DetectAdapters();
    }

    /// <summary>当前是否为专家模式。</summary>
    public bool IsExpert => _mode == WizardMode.Expert;

    /// <summary>DNS 来源选项。</summary>
    public ObservableCollection<DnsOption> DnsOptions { get; } = [];

    /// <summary>检测到的网卡。</summary>
    public ObservableCollection<AdapterOption> Adapters { get; } = [];

    /// <summary>DNS 地址是否只读。</summary>
    public bool DnsFieldsReadOnly => SelectedDnsOption is { IsCustom: false };

    /// <summary>摘要文案。</summary>
    public string SummaryText => _network.IsStaticIpEnabled
        ? _strings.Format(
            "Net.SummaryConfigured",
            IpAddress.Trim(),
            SubnetMask.Trim(),
            Gateway.Trim())
        : _strings.Get("Net.SummarySkipped");

    /// <summary>是否存在 MAC 错误。</summary>
    public bool HasMacError => MacError.Length > 0;

    /// <summary>是否存在 IP 错误。</summary>
    public bool HasIpError => IpError.Length > 0;

    /// <summary>是否存在掩码错误。</summary>
    public bool HasMaskError => MaskError.Length > 0;

    /// <summary>是否存在网关错误。</summary>
    public bool HasGatewayError => GatewayError.Length > 0;

    /// <summary>是否存在 DNS 错误。</summary>
    public bool HasDnsError => DnsError.Length > 0;

    /// <summary>是否展开表单。</summary>
    public bool IsFormExpanded => IsExpert || IsExpanded;

    /// <summary>摘要可见性。</summary>
    public Visibility SummaryVisibility
        => IsFormExpanded ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>表单可见性。</summary>
    public Visibility FormVisibility
        => IsFormExpanded ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>展开按钮可见性。</summary>
    public Visibility ExpandButtonVisibility
        => !IsExpert && !IsExpanded ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>收起按钮可见性。</summary>
    public Visibility CollapseButtonVisibility
        => !IsExpert && IsExpanded ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>未开启提示可见性。</summary>
    public Visibility OffHintVisibility
        => IsStaticIpEnabled ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>风险提示可见性。</summary>
    public Visibility RiskVisibility
        => IsStaticIpEnabled && IsFormExpanded ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>表单字段可见性。</summary>
    public Visibility FieldsVisibility
        => IsStaticIpEnabled ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>写入位置可见性。</summary>
    public Visibility NodePathVisibility
        => IsExpert && IsStaticIpEnabled ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>自动读取本机物理网卡。</summary>
    private void DetectAdapters()
    {
        Adapters.Clear();
        SelectedAdapter = null;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))
                {
                    continue;
                }

                var bytes = nic.GetPhysicalAddress().GetAddressBytes();
                if (bytes.Length != 6)
                {
                    continue;
                }

                var mac = string.Join(
                    "-",
                    bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
                Adapters.Add(new AdapterOption(nic.Description, mac));
            }
        }
        catch (NetworkInformationException)
        {
            DetectMessage = _strings.Get("Net.DetectFailed");
            return;
        }

        DetectMessage = Adapters.Count == 0 ? _strings.Get("Net.DetectEmpty") : string.Empty;
    }

    /// <summary>校验并写回会话。</summary>
    /// <returns>是否通过。</returns>
    public bool Validate()
    {
        _network.IsStaticIpEnabled = IsStaticIpEnabled;
        _network.MacAddress = MacAddress;
        _network.IpAddress = IpAddress;
        _network.SubnetMask = SubnetMask;
        _network.Gateway = Gateway;
        MacError = string.Empty;
        IpError = string.Empty;
        MaskError = string.Empty;
        GatewayError = string.Empty;
        DnsError = string.Empty;

        if (!IsStaticIpEnabled)
        {
            return true;
        }

        var issues = UnattendValidator.ValidateNetwork(_network, _presetsCache);
        foreach (var issue in issues)
        {
            var message = _strings.Get(issue.ResourceKey);
            switch (issue.Field)
            {
                case "Mac":
                    MacError = message;
                    break;
                case "Ip":
                    IpError = message;
                    break;
                case "Mask":
                    MaskError = message;
                    break;
                case "Gateway":
                    GatewayError = message;
                    break;
                case "Dns":
                    DnsError = message;
                    break;
                default:
                    DnsError = message;
                    break;
            }
        }

        return issues.Count == 0;
    }

    partial void OnIsStaticIpEnabledChanged(bool value)
    {
        if (_loading)
        {
            return;
        }

        _network.IsStaticIpEnabled = value;
        RefreshComputed();
    }

    partial void OnSelectedDnsOptionChanged(DnsOption? value)
    {
        if (value is null)
        {
            return;
        }

        if (!_loading)
        {
            _network.DnsPresetId = value.Id;
            _network.DnsSource = value.IsCustom
                ? DnsSourceMode.Custom
                : value.IsAutomatic ? DnsSourceMode.Automatic : DnsSourceMode.Preset;
            if (value.IsCustom)
            {
                var parts = _network.CustomDnsServers.Split(
                    ',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                PrimaryDns = parts.ElementAtOrDefault(0) ?? string.Empty;
                SecondaryDns = parts.ElementAtOrDefault(1) ?? string.Empty;
            }
            else
            {
                PrimaryDns = value.Primary ?? string.Empty;
                SecondaryDns = value.Secondary ?? string.Empty;
            }

            DnsError = string.Empty;
        }

        OnPropertyChanged(nameof(DnsFieldsReadOnly));
    }

    partial void OnPrimaryDnsChanged(string value)
    {
        if (!_loading)
        {
            DnsError = string.Empty;
            if (SelectedDnsOption?.IsCustom == true)
            {
                SyncCustomDns();
            }
        }
    }

    partial void OnSecondaryDnsChanged(string value)
    {
        if (!_loading)
        {
            DnsError = string.Empty;
            if (SelectedDnsOption?.IsCustom == true)
            {
                SyncCustomDns();
            }
        }
    }

    partial void OnSelectedAdapterChanged(AdapterOption? value)
    {
        if (value is null || _loading)
        {
            return;
        }

        MacAddress = value.Mac;
        _network.AdapterDescription = value.Description;
    }

    partial void OnMacAddressChanged(string value)
    {
        if (!_loading)
        {
            _network.MacAddress = value;
            MacError = string.Empty;
        }
    }

    partial void OnIpAddressChanged(string value)
    {
        if (!_loading)
        {
            _network.IpAddress = value;
            IpError = string.Empty;
            OnPropertyChanged(nameof(SummaryText));
        }
    }

    partial void OnSubnetMaskChanged(string value)
    {
        if (!_loading)
        {
            _network.SubnetMask = value;
            MaskError = string.Empty;
            OnPropertyChanged(nameof(SummaryText));
        }
    }

    partial void OnGatewayChanged(string value)
    {
        if (!_loading)
        {
            _network.Gateway = value;
            GatewayError = string.Empty;
            OnPropertyChanged(nameof(SummaryText));
        }
    }

    partial void OnIsExpandedChanged(bool value) => RefreshComputed();

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

    private List<DnsPreset> _presetsCache = [];

    private void BuildDnsOptions(IReadOnlyList<DnsPreset> presets)
    {
        _presetsCache = [.. presets];
        var automaticLabel = _strings.Get("Net.DnsAutomaticOption");
        var customLabel = _strings.Get("Net.DnsCustomLabel");
        var automatic = new DnsOption("dhcp", automaticLabel, false, true, false, null, null);
        foreach (var preset in presets)
        {
            if (string.Equals(preset.Id, "dhcp", StringComparison.OrdinalIgnoreCase))
            {
                automatic = new DnsOption(
                    preset.Id,
                    preset.DisplayName,
                    false,
                    preset.Mode == DnsPresetMode.Automatic,
                    preset.Mode == DnsPresetMode.Static,
                    preset.Primary,
                    preset.Secondary);
            }
            else
            {
                DnsOptions.Add(new DnsOption(
                    preset.Id,
                    preset.DisplayName,
                    false,
                    preset.Mode == DnsPresetMode.Automatic,
                    preset.Mode == DnsPresetMode.Static,
                    preset.Primary,
                    preset.Secondary));
            }
        }

        DnsOptions.Insert(0, automatic);
        DnsOptions.Add(new DnsOption("custom", customLabel, true, false, false, null, null));
    }

    private DnsOption ResolveInitialOption()
    {
        if (_network.DnsSource == DnsSourceMode.Custom)
        {
            return DnsOptions.First(option => option.IsCustom);
        }

        if (_network.DnsSource == DnsSourceMode.Preset)
        {
            return DnsOptions.FirstOrDefault(option =>
                !option.IsCustom && string.Equals(option.Id, _network.DnsPresetId, StringComparison.OrdinalIgnoreCase))
                ?? DnsOptions[0];
        }

        return DnsOptions[0];
    }

    private void SyncCustomDns()
    {
        var servers = new[] { PrimaryDns.Trim(), SecondaryDns.Trim() }
            .Where(value => value.Length > 0);
        _network.CustomDnsServers = string.Join(",", servers);
    }

    private void RefreshComputed()
    {
        OnPropertyChanged(nameof(IsFormExpanded));
        OnPropertyChanged(nameof(SummaryVisibility));
        OnPropertyChanged(nameof(FormVisibility));
        OnPropertyChanged(nameof(ExpandButtonVisibility));
        OnPropertyChanged(nameof(CollapseButtonVisibility));
        OnPropertyChanged(nameof(OffHintVisibility));
        OnPropertyChanged(nameof(RiskVisibility));
        OnPropertyChanged(nameof(FieldsVisibility));
        OnPropertyChanged(nameof(NodePathVisibility));
        OnPropertyChanged(nameof(SummaryText));
    }
}
