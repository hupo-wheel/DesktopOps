using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Core.Unattend;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 4 步：计算机名。</summary>
public sealed partial class DeviceNameStepViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly DeviceNameConfig _device;
    private readonly DomainJoinConfig _join;

    [ObservableProperty]
    public partial string ComputerName { get; set; }

    [ObservableProperty]
    public partial bool UseRandomName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    public partial string NameError { get; set; }

    /// <summary>创建第 4 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="strings">资源文案。</param>
    public DeviceNameStepViewModel(WizardSession session, StringResources strings)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(strings);
        _strings = strings;
        _device = session.Configuration.DeviceName;
        _join = session.Configuration.DomainJoin;
        ComputerName = _device.ComputerName;
        UseRandomName = _device.UseRandomName;
        NameError = string.Empty;
    }

    /// <summary>是否存在名称错误。</summary>
    public bool HasNameError => NameError.Length > 0;

    /// <summary>校验并写回会话。</summary>
    /// <returns>是否通过。</returns>
    public bool Validate()
    {
        _device.ComputerName = ComputerName;
        _device.UseRandomName = UseRandomName;
        NameError = string.Empty;

        var issues = UnattendValidator.ValidateDeviceName(_device, _join);
        if (issues.Count > 0)
        {
            NameError = _strings.Get(issues[0].ResourceKey);
        }

        return !HasNameError;
    }

    partial void OnComputerNameChanged(string value) => _device.ComputerName = value;

    partial void OnUseRandomNameChanged(bool value) => _device.UseRandomName = value;
}
