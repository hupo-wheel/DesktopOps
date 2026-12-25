using System.Text.Json;

namespace DesktopOps.Infrastructure.Tools.FontChanger;

/// <summary>系统界面字体快照（不透明字节，由 <see cref="ISystemFontApi"/> 解释）。</summary>
/// <param name="NonClientMetrics">NONCLIENTMETRICS 原始字节。</param>
/// <param name="IconFont">图标标题 LOGFONT 原始字节。</param>
public sealed record SystemFontSnapshot(byte[] NonClientMetrics, byte[] IconFont);

/// <summary>系统界面字体读写抽象（便于单元测试替换 P/Invoke）。</summary>
public interface ISystemFontApi
{
    /// <summary>读取当前标题栏/图标/调色板/状态栏/消息框/菜单字体。</summary>
    SystemFontSnapshot Capture();

    /// <summary>把六类系统界面字体统一设置为指定字体。</summary>
    void Apply(string faceName, double pointSize, bool bold);

    /// <summary>恢复先前捕获的快照。</summary>
    void Restore(SystemFontSnapshot snapshot);
}

/// <summary>字体备份文件模型。</summary>
public sealed class FontBackupDocument
{
    /// <summary>备份时间（UTC，ISO 8601）。</summary>
    public string CreatedAtUtc { get; set; } = string.Empty;

    /// <summary>NONCLIENTMETRICS 原始字节（Base64）。</summary>
    public string NonClientMetrics { get; set; } = string.Empty;

    /// <summary>图标标题 LOGFONT 原始字节（Base64）。</summary>
    public string IconFont { get; set; } = string.Empty;
}

/// <summary>
/// 字体修改核心服务（二创移植自 Tatsu-syo/noMeiryoUI，MIT）：
/// 应用前保存一次性原始快照到 JSON，支持从快照恢复；不直接写注册表，
/// 与 noMeiryoUI 一样通过 SystemParametersInfo 更新系统界面字体。
/// </summary>
public sealed class FontChangerService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly ISystemFontApi _api;
    private readonly string _backupPath;

    /// <summary>创建服务。</summary>
    /// <param name="api">系统字体 API。</param>
    /// <param name="backupPath">原始字体备份 JSON 路径。</param>
    public FontChangerService(ISystemFontApi api, string backupPath)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        _backupPath = Path.GetFullPath(backupPath);
    }

    /// <summary>是否存在可用备份。</summary>
    public bool HasBackup => File.Exists(_backupPath);

    /// <summary>备份文件路径。</summary>
    public string BackupPath => _backupPath;

    /// <summary>应用系统界面字体；首次应用前保存原始字体快照（重复应用不覆盖原始快照）。</summary>
    /// <param name="faceName">字体名称（如 Microsoft YaHei UI）。</param>
    /// <param name="pointSize">字号（磅，5..72）。</param>
    /// <param name="bold">是否粗体。</param>
    /// <returns>结果说明。</returns>
    public string Apply(string faceName, double pointSize, bool bold)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(faceName);
        var trimmed = faceName.Trim();
        if (trimmed.Length > 64 || trimmed.IndexOfAny(['\r', '\n', '\0', ',', ';']) >= 0)
        {
            throw new ArgumentException("字体名称非法（不允许换行、逗号、分号或超过 64 个字符）。", nameof(faceName));
        }

        if (double.IsNaN(pointSize) || pointSize < 5 || pointSize > 72)
        {
            throw new ArgumentOutOfRangeException(nameof(pointSize), "字号必须在 5 到 72 磅之间。");
        }

        var createdBackup = !HasBackup;
        if (createdBackup)
        {
            var snapshot = _api.Capture();
            SaveBackup(snapshot);
        }

        _api.Apply(trimmed, pointSize, bold);
        var style = bold ? "粗体" : "常规";
        return createdBackup
            ? $"已将标题栏、图标、调色板、状态栏、消息框、菜单字体设置为 {trimmed}（{pointSize:0.##} 磅，{style}）；原始字体已备份到 {_backupPath}，可随时恢复（部分系统窗口需重新打开或注销后生效）。"
            : $"已将系统界面字体设置为 {trimmed}（{pointSize:0.##} 磅，{style}）；原始备份仍保留在 {_backupPath}。";
    }

    /// <summary>从备份快照恢复原始系统界面字体。</summary>
    /// <returns>结果说明。</returns>
    public string Restore()
    {
        if (!File.Exists(_backupPath))
        {
            throw new InvalidOperationException("没有可恢复的字体备份（尚未通过本工具修改过字体）。");
        }

        var document = JsonSerializer.Deserialize<FontBackupDocument>(File.ReadAllText(_backupPath), JsonOptions)
            ?? throw new InvalidOperationException("字体备份文件内容为空或已损坏。");
        try
        {
            var snapshot = new SystemFontSnapshot(
                Convert.FromBase64String(document.NonClientMetrics),
                Convert.FromBase64String(document.IconFont));
            _api.Restore(snapshot);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("字体备份文件已损坏，无法恢复。", exception);
        }

        return "已从备份恢复原始系统界面字体（标题栏、图标、调色板、状态栏、消息框、菜单）；部分系统窗口需重新打开或注销后生效。";
    }

    private void SaveBackup(SystemFontSnapshot snapshot)
    {
        var directory = Path.GetDirectoryName(_backupPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = new FontBackupDocument
        {
            CreatedAtUtc = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            NonClientMetrics = Convert.ToBase64String(snapshot.NonClientMetrics),
            IconFont = Convert.ToBase64String(snapshot.IconFont)
        };
        var temporary = _backupPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(temporary, _backupPath, overwrite: true);
    }
}
