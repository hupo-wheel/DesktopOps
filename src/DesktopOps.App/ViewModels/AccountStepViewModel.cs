using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Unattend;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 4 步：本地账户。</summary>
public sealed partial class AccountStepViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly AccountConfig _account;
    private readonly bool _isServerImage;

    [ObservableProperty]
    public partial string UserName { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; }

    [ObservableProperty]
    public partial string ConfirmPassword { get; set; }

    [ObservableProperty]
    public partial bool AddToAdministrators { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUserNameError))]
    public partial string UserNameError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordError))]
    public partial string PasswordError { get; set; }

    /// <summary>创建第 4 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="strings">资源文案。</param>
    public AccountStepViewModel(WizardSession session, StringResources strings)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(strings);
        _strings = strings;
        _account = session.Configuration.Account;
        _isServerImage = session.IsServerImage;
        UserName = _isServerImage ? string.Empty : _account.UserName;
        Password = _account.Password;
        ConfirmPassword = _account.Password;
        AddToAdministrators = _isServerImage || _account.AddToAdministrators;
        UserNameError = string.Empty;
        PasswordError = string.Empty;
        if (_isServerImage)
        {
            _account.UserName = string.Empty;
            _account.AddToAdministrators = true;
        }
    }

    /// <summary>当前镜像是否为 Windows Server（服务器系统不创建新用户）。</summary>
    public bool IsServerImage => _isServerImage;

    /// <summary>用户名是否可编辑（服务器镜像时锁定为内置 Administrator）。</summary>
    public bool IsUserNameEditable => !_isServerImage;

    /// <summary>服务器账户提示可见性。</summary>
    public Visibility ServerAccountVisibility => _isServerImage ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>密码填写说明。</summary>
    public string PasswordHint => _isServerImage
        ? "设置密码时必须符合 Windows 密码复杂度：至少 6 个字符，包含大写字母、小写字母、数字、符号四类中的至少三类，且不能包含 Administrator 或其中连续 3 个及以上字符；留空表示不设置密码。"
        : _strings.Get("Account.PasswordHint");

    /// <summary>是否存在用户名错误。</summary>
    public bool HasUserNameError => UserNameError.Length > 0;

    /// <summary>是否存在密码错误。</summary>
    public bool HasPasswordError => PasswordError.Length > 0;

    /// <summary>校验并写回会话。</summary>
    /// <returns>是否通过。</returns>
    public bool Validate()
    {
        if (_isServerImage)
        {
            UserName = string.Empty;
            _account.UserName = string.Empty;
            _account.AddToAdministrators = true;
        }
        else
        {
            _account.UserName = UserName;
            _account.AddToAdministrators = AddToAdministrators;
        }

        _account.Password = Password;
        UserNameError = string.Empty;
        PasswordError = string.Empty;

        var issues = UnattendValidator.ValidateAccount(_account);
        if (issues.Count > 0)
        {
            UserNameError = _strings.Get(issues[0].ResourceKey);
        }

        if (Password.Length > 0 && !string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
        {
            PasswordError = _strings.Get("Account.PasswordMismatch");
        }
        else if (Password.Length > 0 && _isServerImage)
        {
            var complexityIssues = WindowsPasswordComplexity.Validate(Password, _account.EffectiveUserName);
            if (complexityIssues.Count > 0)
            {
                PasswordError = "密码不符合 Windows 密码复杂度要求：" + string.Join("；", complexityIssues) + "。";
            }
        }

        return !HasUserNameError && !HasPasswordError;
    }

    partial void OnUserNameChanged(string value) => _account.UserName = value;

    partial void OnPasswordChanged(string value) => _account.Password = value;

    partial void OnAddToAdministratorsChanged(bool value) => _account.AddToAdministrators = value;
}
