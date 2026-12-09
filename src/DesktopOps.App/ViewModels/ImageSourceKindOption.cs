using DesktopOps.Core.Images;

namespace DesktopOps.App.ViewModels;

/// <summary>源类型下拉项。</summary>
/// <param name="Kind">源类型。</param>
/// <param name="DisplayName">显示名称。</param>
/// <param name="Description">用途说明。</param>
/// <param name="Placeholder">地址格式提示；不指向任何内置站点。</param>
public sealed record ImageSourceKindOption(
    ImageSourceKind Kind,
    string DisplayName,
    string Description,
    string Placeholder);
