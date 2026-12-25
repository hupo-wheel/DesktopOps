using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Tools.ProfileRelocation;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>
/// kind=profile-relocation 的小工具处理器：把清单条目分派给 <see cref="ProfileRelocationService"/>，
/// 支持在线迁移常用文件夹、离线完整迁移用户配置文件与恢复上次迁移，dry-run 仅输出计划。
/// 参数：action（known-folders 默认 / full-profile / restore）、target（目标目录）、sid（完整迁移的用户 SID）、removeSource（true/false）。
/// </summary>
public sealed class ProfileRelocationToolHandler : IToolHandler, IToolStatusHandler
{
    /// <summary>处理器类型标识。</summary>
    public const string HandlerKind = "profile-relocation";

    private readonly ProfileRelocationService _service;

    /// <summary>创建处理器。</summary>
    /// <param name="service">家目录迁移服务。</param>
    public ProfileRelocationToolHandler(ProfileRelocationService service)
        => _service = service ?? throw new ArgumentNullException(nameof(service));

    /// <inheritdoc />
    public string Kind => HandlerKind;

    /// <inheritdoc />
    public Task<ToolStatus> GetStatusAsync(ToolDescriptor tool, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        cancellationToken.ThrowIfCancellationRequested();
        var inspection = _service.Inspect();
        var moved = inspection.KnownFolders
            .Where(folder => !folder.IsInsideProfile)
            .Select(folder => folder.DisplayName)
            .ToList();
        var parts = new List<string>
        {
            $"当前用户 {inspection.UserName}，配置文件位于 {inspection.ProfilePath}",
            moved.Count == 0
                ? "常用文件夹均在配置文件目录内"
                : "常用文件夹已迁移：" + string.Join("、", moved),
            inspection.BackupMessage
        };
        return Task.FromResult(new ToolStatus(ToolStatusKind.Ready, string.Join("；", parts)));
    }

    /// <inheritdoc />
    public async Task<ToolExecutionResult> ExecuteAsync(
        ToolDescriptor tool,
        ToolExecutionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(request);
        var parameters = request.Parameters ?? new Dictionary<string, string>();
        var action = Read(parameters, "action").ToLowerInvariant();
        var mode = action switch
        {
            "" or "known-folders" => ProfileRelocationMode.KnownFolders,
            "full-profile" => ProfileRelocationMode.FullProfile,
            "restore" => ProfileRelocationMode.Restore,
            _ => (ProfileRelocationMode?)null
        };
        if (mode is null)
        {
            return new ToolExecutionResult(
                false,
                request.DryRun,
                "未知的家目录迁移操作：" + action + "（支持 known-folders / full-profile / restore）。");
        }

        var removeSource = bool.TryParse(Read(parameters, "removeSource"), out var parsed) && parsed;
        var options = new ProfileRelocationOptions(
            mode.Value,
            Read(parameters, "target"),
            Read(parameters, "sid"),
            removeSource);
        var result = await _service.ExecuteAsync(options, request.DryRun, progress, cancellationToken).ConfigureAwait(false);
        return new ToolExecutionResult(result.Succeeded, result.DryRun, result.Message);
    }

    private static string Read(IReadOnlyDictionary<string, string> parameters, string key)
        => parameters.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : string.Empty;
}
