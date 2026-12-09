using DesktopOps.Core.Images;
using DesktopOps.Core.Unattend;

namespace DesktopOps.App.Services;

/// <summary>镜像向导跨步骤共享状态；只保存在内存中，不写入磁盘。</summary>
public sealed class WizardSession
{
    /// <summary>已获取并校验的缓存镜像。</summary>
    public CachedImage? AcquiredImage { get; set; }

    /// <summary>用户选择的镜像索引。</summary>
    public ImageIndexInfo? SelectedIndex { get; set; }

    /// <summary>第 3–6 步收集的配置草稿。</summary>
    public WizardConfiguration Configuration { get; private set; } = new();

    /// <summary>上一次生成（未遮蔽）的 unattend XML，用于节点级差异。</summary>
    public string? LastGeneratedXml { get; set; }

    /// <summary>清空向导状态。</summary>
    public void Reset()
    {
        AcquiredImage = null;
        SelectedIndex = null;
        Configuration = new WizardConfiguration();
        LastGeneratedXml = null;
    }
}
