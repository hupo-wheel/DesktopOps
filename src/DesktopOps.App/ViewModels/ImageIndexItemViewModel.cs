using System.Globalization;
using DesktopOps.App.Services;
using DesktopOps.Core.Images;
using Microsoft.UI.Xaml;

namespace DesktopOps.App.ViewModels;

/// <summary>WIM/ESD 索引的显示模型。</summary>
public sealed class ImageIndexItemViewModel
{
    /// <summary>创建索引显示模型。</summary>
    /// <param name="info">索引信息。</param>
    public ImageIndexItemViewModel(ImageIndexInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        Info = info;

        var meta = new List<string>();
        AddIfPresent(meta, info.Architecture);
        AddIfPresent(meta, info.Version);
        AddIfPresent(meta, info.Edition);
        if (info.IsBootable is bool bootable)
        {
            meta.Add(bootable ? "可启动" : "不可启动");
        }

        if (info.ExpandedSizeBytes is long size)
        {
            meta.Add($"展开 {DisplayFormat.Bytes(size)}");
        }

        MetaText = string.Join(" · ", meta);
        Description = info.Description ?? string.Empty;
        LanguagesText = info.Languages is { Count: > 0 }
            ? $"语言：{string.Join(", ", info.Languages)}"
            : string.Empty;
    }

    /// <summary>原始索引信息。</summary>
    public ImageIndexInfo Info { get; }

    /// <summary>索引编号文本。</summary>
    public string IndexText => string.Format(
        CultureInfo.CurrentCulture,
        "索引 {0}",
        Info.Index);

    /// <summary>名称。</summary>
    public string Name => Info.Name;

    /// <summary>架构、版本、版本类别、可启动与展开大小。</summary>
    public string MetaText { get; }

    /// <summary>元数据可见性。</summary>
    public Visibility MetaVisibility
        => MetaText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>描述。</summary>
    public string Description { get; }

    /// <summary>描述可见性。</summary>
    public Visibility DescriptionVisibility
        => Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>语言列表文本。</summary>
    public string LanguagesText { get; }

    /// <summary>语言列表可见性。</summary>
    public Visibility LanguagesVisibility
        => LanguagesText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private static void AddIfPresent(List<string> values, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values.Add(value);
        }
    }
}
