using DesktopOps.Core.Software;

namespace DesktopOps.Infrastructure.Software;

/// <summary>已校验软件目录的只读索引。</summary>
internal sealed class SoftwareCatalogIndex
{
    private SoftwareCatalogIndex(
        string manifestPath,
        SoftwareCatalogDocument document,
        IReadOnlyDictionary<string, SoftwareItemDefinition> byId,
        IReadOnlyDictionary<int, string> phaseNames)
    {
        ManifestPath = manifestPath;
        Document = document;
        ById = byId;
        PhaseNames = phaseNames;
    }

    public string ManifestPath { get; }

    public SoftwareCatalogDocument Document { get; }

    public IReadOnlyDictionary<string, SoftwareItemDefinition> ById { get; }

    public IReadOnlyDictionary<int, string> PhaseNames { get; }

    public static SoftwareCatalogIndex Load(string manifestPath)
    {
        var document = SoftwareCatalogManifestLoader.Load(manifestPath);
        var byId = document.Items.ToDictionary(item => item.Id!, StringComparer.Ordinal);
        var phaseNames = new Dictionary<int, string>();
        foreach (var phase in document.Phases)
        {
            if (phase.Phase is { } number && !string.IsNullOrWhiteSpace(phase.Name))
            {
                phaseNames[number] = phase.Name!;
            }
        }

        return new SoftwareCatalogIndex(Path.GetFullPath(manifestPath), document, byId, phaseNames);
    }

    public string GetPhaseName(int phase)
        => PhaseNames.TryGetValue(phase, out var name) ? name : SoftwarePhases.GetDefaultName(phase);

    public SoftwareCatalogItem ToCatalogItem(SoftwareItemDefinition item)
    {
        var phase = item.Phase ?? 0;
        return new SoftwareCatalogItem(
            item.Id!,
            item.Name!,
            item.Publisher!,
            item.Version!,
            item.Category!,
            item.Description ?? string.Empty,
            DescribeSource(item))
        {
            Group = item.Group ?? string.Empty,
            Phase = phase,
            PhaseName = GetPhaseName(phase),
            DefaultSelected = item.DefaultSelected == true,
            SelectionGroup = item.SelectionGroup,
            DependsOn = item.DependsOn.ToArray(),
            AutoSelectWith = item.AutoSelectWith.ToArray(),
            RequiresAdmin = item.RequiresAdmin == true,
            IsDeveloperTool = item.IsDeveloperTool == true,
            DownloadKind = item.Download?.Type ?? string.Empty,
            InstallKind = item.Install?.Kind ?? string.Empty,
            ManualDownload = string.Equals(item.Download?.Type, "manual", StringComparison.OrdinalIgnoreCase),
            ManualUrl = item.Download is { Type: not null } && string.Equals(item.Download.Type, "manual", StringComparison.OrdinalIgnoreCase)
                ? item.Download.Url ?? string.Empty
                : string.Empty,
            WingetPackageId = item.Download?.PackageId ?? string.Empty,
            GitHubRepo = item.Download?.Repo ?? string.Empty,
            GitHubAssetRegex = item.Download?.AssetRegex ?? string.Empty,
            DownloadUrl = item.Download?.Url ?? string.Empty,
            DetectionDisplayNamePatterns = item.Detect?.DisplayNamePatterns.ToArray() ?? Array.Empty<string>(),
            DetectionPublisherPatterns = item.Detect?.PublisherPatterns.ToArray() ?? Array.Empty<string>(),
            DetectionAppxName = item.Detect?.AppxName ?? string.Empty,
            DetectionFilePaths = item.Detect?.FilePaths.ToArray() ?? Array.Empty<string>(),
            UninstallKind = item.Uninstall?.Kind ?? string.Empty,
            UninstallPackageName = item.Uninstall?.PackageName ?? string.Empty,
            PostInstallSummary = DescribePostInstall(item.PostInstall)
        };
    }

    /// <summary>生成装后处理摘要（不包含任何实际执行）。</summary>
    public static string DescribePostInstall(PostInstallDefinition? postInstall)
    {
        if (postInstall is null)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        if (postInstall.DesktopShortcutRenames.Count > 0)
        {
            parts.Add($"重命名桌面快捷方式（{postInstall.DesktopShortcutRenames.Count} 项）");
        }

        if (postInstall.SourceMirrors.Count > 0)
        {
            parts.Add($"配置软件源镜像（{postInstall.SourceMirrors.Count} 项）");
        }

        if (postInstall.PwshCompletion is not null)
        {
            parts.Add("写入 pwsh 补全配置");
        }

        return string.Join("、", parts);
    }

    public IEnumerable<SoftwareItemDefinition> OrderedItems()
        => Document.Items
            .OrderBy(item => item.Phase ?? 0)
            .ThenBy(item => item.Order ?? int.MaxValue)
            .ThenBy(item => item.Id, StringComparer.Ordinal);

    public static string DescribeSource(SoftwareItemDefinition item)
    {
        if (string.Equals(item.Install?.Kind, "scoop", StringComparison.OrdinalIgnoreCase))
        {
            return "官方 install.ps1 + 源镜像测速选优（rate-mirrors 思路）";
        }

        var download = item.Download;
        if (download is null)
        {
            return "未配置";
        }

        var isManualImport = string.Equals(item.Install?.Kind, "manualImport", StringComparison.OrdinalIgnoreCase);
        return download.Type?.ToLowerInvariant() switch
        {
            "githubrelease" => $"GitHub Release：{download.Repo}（自动选路）",
            "api" => "官方动态直链（自动解析并选路）",
            "direct" => IsGitHubUrl(download.Url)
                ? "GitHub 镜像（自动选路）"
                : "官方直链（自动选路）",
            "winget" => $"winget：{download.PackageId}",
            "command" => $"官方命令：{download.Command}",
            "manual" => string.IsNullOrWhiteSpace(download.Url) ? "官方入口（手动下载）" : $"官方入口：{download.Url}",
            "local" => isManualImport ? "手工导入（用户指定本地文件）" : "本地安装包（用户指定路径）",
            _ => download.Type ?? "未配置"
        };
    }

    private static bool IsGitHubUrl(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("media.githubusercontent.com", StringComparison.OrdinalIgnoreCase));
}

/// <summary>基于 manifests/software/catalog.yaml 的软件目录提供程序。</summary>
public sealed class ManifestSoftwareCatalogProvider : ISoftwareCatalogProvider
{
    private readonly string _manifestPath;

    /// <summary>创建提供程序。</summary>
    public ManifestSoftwareCatalogProvider(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        _manifestPath = manifestPath;
    }

    /// <inheritdoc />
    public Task<SoftwareCatalogResult> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var index = SoftwareCatalogIndex.Load(_manifestPath);
            var items = index.OrderedItems().Select(index.ToCatalogItem).ToArray();
            return Task.FromResult(new SoftwareCatalogResult(
                true,
                $"已加载 {items.Length} 个软件，按 P0-P6 阶段排序；开发工具默认不勾选并排在最后。",
                items));
        }
        catch (Exception exception) when (exception is SoftwareCatalogException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new SoftwareCatalogResult(
                false,
                "软件目录加载失败：" + exception.Message,
                Array.Empty<SoftwareCatalogItem>()));
        }
    }
}
