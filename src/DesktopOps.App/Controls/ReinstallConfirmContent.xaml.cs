using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.Controls;

/// <summary>重装前最终确认弹窗内容：危险警示横幅、待执行操作清单与倒计时进度。</summary>
public sealed partial class ReinstallConfirmContent : UserControl
{
    /// <summary>初始化确认内容。</summary>
    public ReinstallConfirmContent()
    {
        InitializeComponent();
    }

    /// <summary>设置待执行操作清单。</summary>
    /// <param name="items">操作说明列表。</param>
    public void SetActionItems(IEnumerable<string> items)
    {
        ActionItems.ItemsSource = items.ToList();
    }

    /// <summary>更新倒计时进度条。</summary>
    /// <param name="totalSeconds">倒计时总秒数。</param>
    /// <param name="remainingSeconds">剩余秒数。</param>
    public void SetCountdown(int totalSeconds, int remainingSeconds)
    {
        CountdownBar.Maximum = totalSeconds;
        CountdownBar.Value = Math.Clamp(remainingSeconds, 0, totalSeconds);
    }
}
