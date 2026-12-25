using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>
/// kind=profile-relocation 的小工具处理器：家目录完整迁移不做自动判定也不自动修改 ProfileList，
/// 完全交由用户操作；执行动作仅打开 C:\Users 并返回离线/新建账户迁移步骤说明。
/// </summary>
public sealed class ProfileRelocationToolHandler : IToolHandler
{
    /// <summary>处理器类型标识。</summary>
    public const string HandlerKind = "profile-relocation";

    private readonly IProcessRunner _processRunner;

    /// <summary>创建处理器。</summary>
    public ProfileRelocationToolHandler(IProcessRunner processRunner)
        => _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));

    /// <inheritdoc />
    public string Kind => HandlerKind;

    /// <inheritdoc />
    public async Task<ToolExecutionResult> ExecuteAsync(
        ToolDescriptor tool,
        ToolExecutionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(request);
        var usersRoot = Path.GetDirectoryName(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(usersRoot))
        {
            usersRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System)[..3], "Users");
        }

        var guide = BuildGuide(usersRoot);
        if (request.DryRun)
        {
            progress?.Report(1);
            return new ToolExecutionResult(
                true,
                true,
                "预演：将打开 " + usersRoot + " 并展示迁移步骤（不自动判定旧家目录位置，不自动修改系统）；未实际打开文件夹。\n" + guide);
        }

        var opened = true;
        string? openError = null;
        try
        {
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "explorer.exe",
                    Arguments = [usersRoot],
                    Timeout = TimeSpan.FromSeconds(30)
                },
                cancellationToken).ConfigureAwait(false);
            opened = result.ExitCode == 0;
            if (!opened)
            {
                openError = "explorer 退出码 " + result.ExitCode;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            opened = false;
            openError = exception.Message;
        }

        progress?.Report(1);
        var prefix = opened
            ? "已打开用户目录：" + usersRoot
            : "未能自动打开目录（" + openError + "），请手动打开：" + usersRoot;
        return new ToolExecutionResult(true, false, prefix + "\n" + guide);
    }

    private static string BuildGuide(string usersRoot)
        => "家目录完整迁移完全交由你操作（程序不自动判定旧家目录在哪个磁盘，也不会自动改 ProfileList）：\n"
            + "1. 离线迁移（推荐）：进入 WinPE 或卸载系统盘后，把原 C:\\Users\\<用户名> 整个文件夹复制到目标盘，例如 D:\\Users\\<用户名>；\n"
            + "2. 修改注册表 HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ProfileList\\<SID> 的 ProfileImagePath 为新的完整路径（SID 可在同一键下按用户名确认）；\n"
            + "3. 新建账户方案：先创建新本地账户并登录生成配置文件，再注销后用管理员账户离线移动文件夹并改 ProfileImagePath；\n"
            + "4. 仅迁移常用文件夹：登录原账户，在“桌面/文档/下载/图片/音乐/视频”文件夹属性 > 位置 中更改路径并移动文件；\n"
            + "5. 操作前请先备份注册表与重要数据；请在 " + usersRoot + " 中确认当前用户名文件夹与历史文件夹。"; 
}
