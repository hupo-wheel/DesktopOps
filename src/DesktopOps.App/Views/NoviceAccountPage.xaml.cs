using System.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Views;

/// <summary>新手第 3 步：用户名设置（本地账户名 + 可选密码；密码仅保存在内存会话，不落盘）。</summary>
public sealed partial class NoviceAccountPage : Page, INotifyPropertyChanged
{
    private readonly AppServices _services;
    private string _userName;
    private string _passwordError = string.Empty;

    /// <summary>初始化用户名设置页面。</summary>
    public NoviceAccountPage()
    {
        var services = ((App)Application.Current).Services;
        _services = services;
        var draft = services.DeploymentDrafts.TryLoad(DeploymentDraft.DefaultJobId, out _);
        if (draft is not null)
        {
            WizardDraftBinder.Apply(draft, services.Wizard);
        }

        IsServerImage = services.Wizard.IsServerImage;
        _userName = IsServerImage
            ? string.Empty
            : services.Wizard.Configuration.Account.UserName ?? string.Empty;
        InitializeComponent();
        if (IsServerImage)
        {
            ApplyAccountToSession();
        }

        PasswordInput.Password = services.Wizard.Configuration.Account.Password;
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>当前镜像是否为 Windows Server（服务器系统不创建新用户，使用内置 Administrator）。</summary>
    public bool IsServerImage { get; }

    /// <summary>用户名输入框可见性（服务器镜像时隐藏）。</summary>
    public Visibility UserNameEditorVisibility => IsServerImage ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>服务器账户提示可见性。</summary>
    public Visibility ServerAccountVisibility => IsServerImage ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>密码填写说明（服务器镜像要求满足 Windows 密码复杂度）。</summary>
    public string PasswordHint => IsServerImage
        ? "设置密码时必须符合 Windows 密码复杂度：至少 6 个字符；包含大写字母、小写字母、数字、符号四类中的至少三类；且不能包含 Administrator 或其中连续 3 个及以上的字符。留空表示不设置密码。"
        : "留空 = 不设置密码（空密码，首次开机自动登录进入桌面）";

    /// <summary>登录用户名（空 = 使用内置 Administrator）。</summary>
    public string UserName
    {
        get => _userName;
        set
        {
            var next = value ?? string.Empty;
            if (_userName == next)
            {
                return;
            }

            _userName = next;
            ApplyAccountToSession();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccountSummary)));
        }
    }

    /// <summary>密码复杂度校验错误文本。</summary>
    public string PasswordError
    {
        get => _passwordError;
        private set
        {
            if (_passwordError == value)
            {
                return;
            }

            _passwordError = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PasswordError)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPasswordError)));
        }
    }

    /// <summary>是否存在密码错误。</summary>
    public bool HasPasswordError => _passwordError.Length > 0;

    /// <summary>登录账户摘要。</summary>
    public string AccountSummary
    {
        get
        {
            var account = _services.Wizard.Configuration.Account;
            var password = string.IsNullOrEmpty(account.Password) ? "不设置密码（空密码，首次开机自动登录进入桌面）" : "已设置密码";
            if (IsServerImage)
            {
                return "新系统登录账户：Administrator（内置管理员，不创建新用户）；" + password + "。";
            }

            var user = string.IsNullOrWhiteSpace(account.UserName) ? "Administrator（默认）" : account.UserName.Trim();
            return "新系统登录账户：" + user + "；" + password + "。";
        }
    }

    private void ApplyAccountToSession()
    {
        var account = _services.Wizard.Configuration.Account;
        if (IsServerImage)
        {
            account.UserName = string.Empty;
            account.AddToAdministrators = true;
        }
        else
        {
            account.UserName = _userName.Trim();
        }

        try
        {
            var baseline = _services.DeploymentDrafts.TryLoad(DeploymentDraft.DefaultJobId, out _)
                ?? DeploymentDraft.CreateDefault();
            baseline.Account.UserName = account.UserName;
            baseline.Account.AddToAdministrators = account.AddToAdministrators;
            _services.DeploymentDrafts.Save(baseline);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        _services.Wizard.Configuration.Account.Password = PasswordInput.Password;
        PasswordError = string.Empty;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccountSummary)));
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(DeployTargetStepPage));
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (IsServerImage && PasswordInput.Password.Length > 0)
        {
            var issues = WindowsPasswordComplexity.Validate(PasswordInput.Password, "Administrator");
            if (issues.Count > 0)
            {
                PasswordError = "密码不符合 Windows 密码复杂度要求：" + string.Join("；", issues) + "。";
                return;
            }
        }

        PasswordError = string.Empty;
        Frame?.Navigate(typeof(PostInstallSoftwareStepPage));
    }
}
