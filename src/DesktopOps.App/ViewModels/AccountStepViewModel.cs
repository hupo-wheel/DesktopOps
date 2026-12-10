using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Unattend;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 4 步：本地账户。</summary>
public sealed partial class AccountStepViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly AccountConfig _account;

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
        UserName = _account.UserName;
        Password = _account.Password;
        ConfirmPassword = _account.Password;
        AddToAdministrators = _account.AddToAdministrators;
        UserNameError = string.Empty;
        PasswordError = string.Empty;
    }

    /// <summary>是否存在用户名错误。</summary>
    public bool HasUserNameError => UserNameError.Length > 0;

    /// <summary>是否存在密码错误。</summary>
    public bool HasPasswordError => PasswordError.Length > 0;

    /// <summary>校验并写回会话。</summary>
    /// <returns>是否通过。</returns>
    public bool Validate()
    {
        _account.UserName = UserName;
        _account.Password = Password;
        _account.AddToAdministrators = AddToAdministrators;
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

        return !HasUserNameError && !HasPasswordError;
    }

    partial void OnUserNameChanged(string value) => _account.UserName = value;

    partial void OnPasswordChanged(string value) => _account.Password = value;

    partial void OnAddToAdministratorsChanged(bool value) => _account.AddToAdministrators = value;
}
