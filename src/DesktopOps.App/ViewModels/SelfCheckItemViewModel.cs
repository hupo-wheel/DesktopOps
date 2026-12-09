using DesktopOps.Core.SelfCheck;

namespace DesktopOps.App.ViewModels;

/// <summary>自检项显示模型。</summary>
public sealed class SelfCheckItemViewModel
{
    /// <summary>创建显示模型。</summary>
    /// <param name="item">自检项。</param>
    public SelfCheckItemViewModel(SelfCheckItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Title = item.Title;
        Detail = item.Detail;
        Severity = item.Severity;
        SeverityText = item.Severity switch
        {
            SelfCheckSeverity.Pass => "通过",
            SelfCheckSeverity.Warning => "警告",
            _ => "失败"
        };
    }

    /// <summary>标题。</summary>
    public string Title { get; }

    /// <summary>说明。</summary>
    public string Detail { get; }

    /// <summary>级别。</summary>
    public SelfCheckSeverity Severity { get; }

    /// <summary>级别显示文本。</summary>
    public string SeverityText { get; }
}
