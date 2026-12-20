using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.App.ViewModels;

/// <summary>预检结果展示行。</summary>
public sealed class PreflightCheckItemViewModel
{
    /// <summary>创建预检展示行。</summary>
    /// <param name="title">检查项名称。</param>
    /// <param name="detail">结果说明。</param>
    /// <param name="severity">严重级别。</param>
    public PreflightCheckItemViewModel(string title, string detail, PreflightSeverity severity)
    {
        Title = title;
        Detail = detail;
        Severity = severity;
        SeverityText = severity switch
        {
            PreflightSeverity.Pass => "通过",
            PreflightSeverity.Warning => "注意",
            _ => "需处理"
        };
    }

    /// <summary>检查项名称。</summary>
    public string Title { get; }

    /// <summary>结果说明。</summary>
    public string Detail { get; }

    /// <summary>严重级别。</summary>
    public PreflightSeverity Severity { get; }

    /// <summary>级别文案。</summary>
    public string SeverityText { get; }
}
