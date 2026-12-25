using System.Globalization;
using DesktopOps.Core.Tools;

namespace DesktopOps.Infrastructure.Tools.FontChanger;

/// <summary>
/// kind=font-changer 的小工具处理器：移植自 Tatsu-syo/noMeiryoUI（MIT）的字体修改能力。
/// 与 MacType 冲突：检测到 MacType 已安装/使用时阻止执行；支持 action=apply（默认）与 action=restore。
/// 参数：face（字体名称）、size（磅）、bold（true/false）、action（apply/restore）。
/// </summary>
public sealed class FontChangerToolHandler : IToolHandler, IToolStatusHandler
{
    /// <summary>处理器类型标识。</summary>
    public const string HandlerKind = "font-changer";

    private readonly FontChangerService _service;
    private readonly IToolSystemProbe _probe;

    /// <summary>创建处理器。</summary>
    public FontChangerToolHandler(FontChangerService service, IToolSystemProbe probe)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    /// <inheritdoc />
    public string Kind => HandlerKind;

    /// <inheritdoc />
    public Task<ToolStatus> GetStatusAsync(ToolDescriptor tool, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_probe.IsMacTypeInstalled())
        {
            return Task.FromResult(new ToolStatus(
                ToolStatusKind.Conflict,
                "检测到 MacType：字体修改模块与 MacType 冲突，已禁止执行（使用 MacType 后请勿使用本模块）。"));
        }

        return Task.FromResult(_service.HasBackup
            ? new ToolStatus(ToolStatusKind.Ready, "可用（已存在原始字体备份，可随时恢复）。")
            : new ToolStatus(ToolStatusKind.Ready, "可用：修改当前用户系统界面字体，执行前自动备份原字体。"));
    }

    /// <inheritdoc />
    public Task<ToolExecutionResult> ExecuteAsync(
        ToolDescriptor tool,
        ToolExecutionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(request);
        if (_probe.IsMacTypeInstalled())
        {
            return Task.FromResult(new ToolExecutionResult(
                false,
                request.DryRun,
                "检测到 MacType 已安装/正在使用：字体修改模块与 MacType 冲突，已阻止执行。使用 MacType 后请勿使用本模块。"));
        }

        var parameters = request.Parameters ?? new Dictionary<string, string>();
        var action = parameters.TryGetValue("action", out var actionValue) && !string.IsNullOrWhiteSpace(actionValue)
            ? actionValue.Trim().ToLowerInvariant()
            : "apply";
        if (action == "restore")
        {
            if (request.DryRun)
            {
                progress?.Report(1);
                return Task.FromResult(new ToolExecutionResult(
                    true,
                    true,
                    _service.HasBackup
                        ? "预演：将从备份恢复原始系统界面字体（未实际修改）。"
                        : "预演：当前没有字体备份，实际执行时将失败并提示无可恢复内容。"));
            }

            try
            {
                var message = _service.Restore();
                progress?.Report(1);
                return Task.FromResult(new ToolExecutionResult(true, false, message));
            }
            catch (InvalidOperationException exception)
            {
                return Task.FromResult(new ToolExecutionResult(false, false, exception.Message));
            }
        }

        if (action != "apply")
        {
            return Task.FromResult(new ToolExecutionResult(false, request.DryRun, "未知的字体操作：" + action + "（支持 apply / restore）。"));
        }

        var face = parameters.TryGetValue("face", out var faceValue) && !string.IsNullOrWhiteSpace(faceValue)
            ? faceValue.Trim()
            : "Microsoft YaHei UI";
        var size = 9d;
        if (parameters.TryGetValue("size", out var sizeValue)
            && !double.TryParse(sizeValue, NumberStyles.Float, CultureInfo.InvariantCulture, out size))
        {
            return Task.FromResult(new ToolExecutionResult(false, request.DryRun, "字号参数非法，需为 5..72 之间的数字。"));
        }

        var bold = parameters.TryGetValue("bold", out var boldValue)
            && bool.TryParse(boldValue, out var parsedBold)
            && parsedBold;
        if (request.DryRun)
        {
            progress?.Report(1);
            var style = bold ? "粗体" : "常规";
            return Task.FromResult(new ToolExecutionResult(
                true,
                true,
                $"预演：将把标题栏、图标、调色板、状态栏、消息框、菜单字体设置为 {face}（{size:0.##} 磅，{style}），并先把原始字体备份到 {_service.BackupPath}；未实际修改。"));
        }

        try
        {
            var message = _service.Apply(face, size, bold);
            progress?.Report(1);
            return Task.FromResult(new ToolExecutionResult(true, false, message));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Task.FromResult(new ToolExecutionResult(false, false, "字体修改失败：" + exception.Message));
        }
    }
}
