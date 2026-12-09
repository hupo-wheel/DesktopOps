using System.Globalization;
using DesktopOps.Core.Logging;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>单条日志的显示模型。</summary>
public sealed class LogItemViewModel
{
    /// <summary>创建显示模型。</summary>
    /// <param name="entry">日志记录。</param>
    public LogItemViewModel(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        TimeText = entry.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);
        LevelText = entry.Level switch
        {
            LogLevel.Trace => "跟踪",
            LogLevel.Debug => "调试",
            LogLevel.Information => "信息",
            LogLevel.Warning => "警告",
            LogLevel.Error => "错误",
            _ => "严重"
        };
        Message = entry.Message;

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.StepId))
        {
            details.Add($"步骤：{entry.StepId}");
        }

        if (entry.Properties is { Count: > 0 })
        {
            details.Add(string.Join(
                "   ",
                entry.Properties.Select(pair => $"{pair.Key}={pair.Value}")));
        }

        if (!string.IsNullOrWhiteSpace(entry.Exception))
        {
            details.Add(entry.Exception);
        }

        Detail = string.Join(Environment.NewLine, details);
        DetailVisibility = Detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>本地时间。</summary>
    public string TimeText { get; }

    /// <summary>级别文本。</summary>
    public string LevelText { get; }

    /// <summary>消息。</summary>
    public string Message { get; }

    /// <summary>步骤、结构化字段与异常详情。</summary>
    public string Detail { get; }

    /// <summary>详情可见性。</summary>
    public Visibility DetailVisibility { get; }
}
