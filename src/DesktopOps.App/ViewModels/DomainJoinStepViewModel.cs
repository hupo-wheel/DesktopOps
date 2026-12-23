using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Settings;
using DesktopOps.Core.Unattend;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 6 步：可选加入公司域。</summary>
public sealed partial class DomainJoinStepViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly DomainJoinConfig _join;
    private readonly WizardMode _mode;
    private bool _loading;

    [ObservableProperty]
    public partial bool IsJoinEnabled { get; set; }

    [ObservableProperty]
    public partial int JoinModeIndex { get; set; }

    [ObservableProperty]
    public partial string Domain { get; set; }

    [ObservableProperty]
    public partial string OuPath { get; set; }

    [ObservableProperty]
    public partial string DomainUser { get; set; }

    [ObservableProperty]
    public partial string DomainPassword { get; set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDomainError))]
    public partial string DomainError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOuError))]
    public partial string OuError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCredentialError))]
    public partial string CredentialError { get; set; }

    /// <summary>创建第 6 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="strings">资源文案。</param>
    /// <param name="settings">持久化设置。</param>
    public DomainJoinStepViewModel(
        WizardSession session,
        StringResources strings,
        SettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(settings);
        _strings = strings;
        _join = session.Configuration.DomainJoin;
        _mode = settings.WizardMode;
        JoinModeOptions = [_strings.Get("Join.ModeOfflineOption"), _strings.Get("Join.ModeOnlineOption")];

        _loading = true;
        IsJoinEnabled = _join.IsJoinEnabled;
        JoinModeIndex = _join.Mode == DomainJoinMode.OnlineSpecialize ? 1 : 0;
        Domain = _join.Domain;
        OuPath = _join.OuPath;
        DomainUser = _join.UserName;
        DomainPassword = _join.Password;
        DomainError = string.Empty;
        OuError = string.Empty;
        CredentialError = string.Empty;
        _loading = false;
    }

    /// <summary>当前是否为专家模式。</summary>
    public bool IsExpert => _mode == WizardMode.Expert;

    /// <summary>加域方式选项。</summary>
    public IReadOnlyList<string> JoinModeOptions { get; }

    /// <summary>摘要文案。</summary>
    public string SummaryText => _join.IsJoinEnabled
        ? _strings.Format(
            "Join.SummaryConfigured",
            Domain.Trim(),
            JoinModeOptions[Math.Clamp(JoinModeIndex, 0, JoinModeOptions.Count - 1)])
        : _strings.Get("Join.SummarySkipped");

    /// <summary>是否展开表单。</summary>
    public bool IsFormExpanded => IsExpert || IsExpanded;

    /// <summary>是否存在域名错误。</summary>
    public bool HasDomainError => DomainError.Length > 0;

    /// <summary>是否存在 OU 错误。</summary>
    public bool HasOuError => OuError.Length > 0;

    /// <summary>是否存在凭据错误。</summary>
    public bool HasCredentialError => CredentialError.Length > 0;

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
        => IsJoinEnabled ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>风险提示可见性。</summary>
    public Visibility RiskVisibility
        => IsJoinEnabled && IsFormExpanded ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>表单字段可见性。</summary>
    public Visibility FieldsVisibility
        => IsJoinEnabled ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>写入位置可见性。</summary>
    public Visibility NodePathVisibility
        => IsExpert && IsJoinEnabled ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>校验并写回会话。</summary>
    /// <returns>是否通过。</returns>
    public bool Validate()
    {
        _join.IsJoinEnabled = IsJoinEnabled;
        _join.Mode = JoinModeIndex == 1 ? DomainJoinMode.OnlineSpecialize : DomainJoinMode.OfflineDjoin;
        _join.Domain = Domain;
        _join.OuPath = OuPath;
        _join.UserName = DomainUser;
        _join.Password = DomainPassword;
        DomainError = string.Empty;
        OuError = string.Empty;
        CredentialError = string.Empty;

        if (!IsJoinEnabled)
        {
            return true;
        }

        var issues = UnattendValidator.ValidateDomainJoin(_join);
        foreach (var issue in issues)
        {
            var message = _strings.Get(issue.ResourceKey);
            switch (issue.Field)
            {
                case "Domain":
                    DomainError = message;
                    break;
                case "Ou":
                    OuError = message;
                    break;
                case "Credentials":
                    CredentialError = message;
                    break;
                default:
                    DomainError = message;
                    break;
            }
        }

        return issues.Count == 0;
    }

    partial void OnIsJoinEnabledChanged(bool value)
    {
        if (_loading)
        {
            return;
        }

        _join.IsJoinEnabled = value;
        CredentialError = string.Empty;
        RefreshComputed();
    }

    partial void OnJoinModeIndexChanged(int value)
    {
        if (_loading)
        {
            return;
        }

        _join.Mode = value == 1 ? DomainJoinMode.OnlineSpecialize : DomainJoinMode.OfflineDjoin;
        OnPropertyChanged(nameof(SummaryText));
    }

    partial void OnDomainChanged(string value)
    {
        if (_loading)
        {
            return;
        }

        _join.Domain = value;
        DomainError = string.Empty;
        OnPropertyChanged(nameof(SummaryText));
    }

    partial void OnOuPathChanged(string value)
    {
        if (!_loading)
        {
            _join.OuPath = value;
            OuError = string.Empty;
        }
    }

    partial void OnDomainUserChanged(string value)
    {
        if (!_loading)
        {
            _join.UserName = value;
            CredentialError = string.Empty;
        }
    }

    partial void OnDomainPasswordChanged(string value)
    {
        if (!_loading)
        {
            _join.Password = value;
            CredentialError = string.Empty;
        }
    }

    partial void OnIsExpandedChanged(bool value) => RefreshComputed();

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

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
