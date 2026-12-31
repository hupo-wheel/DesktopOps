using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Software;

/// <summary>软件目录清单加载失败（fail-closed）。</summary>
public sealed class SoftwareCatalogException : Exception
{
    /// <summary>创建异常。</summary>
    public SoftwareCatalogException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    public SoftwareCatalogException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>manifests/software/catalog.yaml 的根模型。</summary>
public sealed class SoftwareCatalogDocument
{
    public int? SchemaVersion { get; set; }

    public string? Kind { get; set; }

    public CatalogMetadata? Metadata { get; set; }

    public RoutePolicySection? RoutePolicy { get; set; }

    public List<PhaseDefinition> Phases { get; set; } = [];

    public List<SoftwareItemDefinition> Items { get; set; } = [];
}

/// <summary>清单元数据。</summary>
public sealed class CatalogMetadata
{
    public string? Id { get; set; }

    public string? DisplayName { get; set; }

    public string? Description { get; set; }

    public bool? RequiresApproval { get; set; }

    public bool? RebootMayBeRequired { get; set; }
}

/// <summary>下载线路探测与评分策略。</summary>
public sealed class RoutePolicySection
{
    public int? ProbeTimeoutMilliseconds { get; set; }

    public int? ProbeBytes { get; set; }

    public double? LatencyWeight { get; set; }

    public double? ThroughputWeight { get; set; }

    public int? CacheMinutes { get; set; }

    public List<GitHubMirrorDefinition> GithubMirrors { get; set; } = [];

    /// <summary>通用镜像前缀（按“前缀 + 原地址”拼接）；hosts 非空时仅对匹配主机的地址生成候选。</summary>
    public List<GitHubMirrorDefinition> Mirrors { get; set; } = [];

    /// <summary>软件源镜像组（rate-mirrors 思路）：每组候选按实测延迟/吞吐排序选优，official 候选兜底。</summary>
    public List<SourceMirrorGroupDefinition> SourceMirrorGroups { get; set; } = [];
}

/// <summary>软件源镜像组（如 Scoop 本体源、main bucket 源）。</summary>
public sealed class SourceMirrorGroupDefinition
{
    public string? Id { get; set; }

    /// <summary>镜像类型（目前仅 gitRepo：候选提供 Git 仓库地址，可选 zip 归档地址）。</summary>
    public string? Kind { get; set; }

    public List<SourceMirrorCandidateDefinition> Candidates { get; set; } = [];
}

/// <summary>软件源镜像候选：每组恰有一个 official 兜底候选。</summary>
public sealed class SourceMirrorCandidateDefinition
{
    public string? Id { get; set; }

    public string? Url { get; set; }

    /// <summary>无 Git 时的 zip 归档镜像地址（可选；缺省回退官方 archive）。</summary>
    public string? ZipUrl { get; set; }

    /// <summary>健康探测专用地址（可选；缺省依次回退 zipUrl、url），如 PyPI 镜像用 /simple/&lt;pkg&gt;/ 探测。</summary>
    public string? ProbeUrl { get; set; }

    public bool? Official { get; set; }
}

/// <summary>下载线路定义：githubMirrors 中空前缀表示直连 GitHub；mirrors 可声明 hosts 过滤。</summary>
public sealed class GitHubMirrorDefinition
{
    public string? Id { get; set; }

    public string? Prefix { get; set; }

    /// <summary>仅用于 mirrors：允许拼接前缀的源站主机（为空表示不限制）。</summary>
    public List<string> Hosts { get; set; } = [];
}

/// <summary>安装阶段定义。</summary>
public sealed class PhaseDefinition
{
    public int? Phase { get; set; }

    public string? Name { get; set; }
}

/// <summary>软件条目定义。</summary>
public sealed class SoftwareItemDefinition
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    public string? Publisher { get; set; }

    public string? Version { get; set; }

    public string? Category { get; set; }

    public string? Group { get; set; }

    public string? Description { get; set; }

    public int? Phase { get; set; }

    public int? Order { get; set; }

    public bool? DefaultSelected { get; set; }

    public string? SelectionGroup { get; set; }

    public List<string> DependsOn { get; set; } = [];

    public List<string> AutoSelectWith { get; set; } = [];

    public bool? RequiresAdmin { get; set; }

    public bool? IsDeveloperTool { get; set; }

    public string? Note { get; set; }

    public DownloadDefinition? Download { get; set; }

    public InstallDefinition? Install { get; set; }

    /// <summary>可选的包管理器卸载规则（pip / uvTool）；未声明时走 Windows 注册表/Appx 卸载通道。</summary>
    public SoftwareUninstallDefinition? Uninstall { get; set; }

    public PostInstallDefinition? PostInstall { get; set; }

    public SoftwareDetectionDefinition? Detect { get; set; }
}

/// <summary>本机已安装检测规则（清单驱动，可选；缺省按名称启发式匹配）。</summary>
public sealed class SoftwareDetectionDefinition
{
    /// <summary>匹配注册表 DisplayName 的正则列表（任一匹配即视为命中）。</summary>
    public List<string> DisplayNamePatterns { get; set; } = [];

    /// <summary>匹配注册表 Publisher 的正则列表（可选，提供时需同时匹配）。</summary>
    public List<string> PublisherPatterns { get; set; } = [];

    /// <summary>MSIX/Appx 包名（如 Microsoft.PowerShell）。</summary>
    public string? AppxName { get; set; }

    /// <summary>CLI 工具安装产物路径（支持 %USERPROFILE% 等环境变量；任一存在即视为已安装）。</summary>
    public List<string> FilePaths { get; set; } = [];
}

/// <summary>安装后处理定义（清单驱动）。</summary>
public sealed class PostInstallDefinition
{
    /// <summary>将桌面快捷方式文件名中的指定文字替换为另一文字。</summary>
    public List<DesktopShortcutRenameDefinition> DesktopShortcutRenames { get; set; } = [];

    /// <summary>安装后按实测速率选优并写入的软件源镜像（如 scoop config / bucket 源、pip 索引）。</summary>
    public List<SourceMirrorPostInstallDefinition> SourceMirrors { get; set; } = [];

    /// <summary>安装后配置 PowerShell 7（pwsh）zsh 风格补全体验（PSReadLine + 工具补全脚本）。</summary>
    public PwshCompletionDefinition? PwshCompletion { get; set; }
}

/// <summary>PowerShell 补全配置：zsh 风格 PSReadLine 交互与工具级补全脚本。</summary>
public sealed class PwshCompletionDefinition
{
    /// <summary>是否写入 PSReadLine 的 zsh 风格交互配置（菜单补全、历史前缀搜索、列表预测）。</summary>
    public bool? ZshStyle { get; set; }

    /// <summary>生成 PowerShell 补全脚本的工具白名单：uv / pip / ww。</summary>
    public List<string> Tools { get; set; } = [];
}

/// <summary>安装后软件源镜像写入规则：选优 group 的胜者写入 scoop configKey / bucket 源或 pip 配置键。</summary>
public sealed class SourceMirrorPostInstallDefinition
{
    public string? Group { get; set; }

    /// <summary>scoop config 键（如 SCOOP_REPO）。</summary>
    public string? ConfigKey { get; set; }

    /// <summary>scoop bucket 名称（如 main）。</summary>
    public string? Bucket { get; set; }

    /// <summary>pip config 键（section.option 形式，如 global.index-url）。</summary>
    public string? PipConfigKey { get; set; }
}

/// <summary>桌面快捷方式重命名规则：文件名中出现 From 时替换为 To。</summary>
public sealed class DesktopShortcutRenameDefinition
{
    public string? From { get; set; }

    public string? To { get; set; }
}

/// <summary>下载来源定义。</summary>
public sealed class DownloadDefinition
{
    /// <summary>githubRelease / direct / api / winget / command / manual / local。</summary>
    public string? Type { get; set; }

    /// <summary>direct 下载地址；api 为官方入口请求地址（支持 {timestamp}/{nonce}/{md5(...)} 模板）。</summary>
    public string? Url { get; set; }

    public List<string> Urls { get; set; } = [];

    public string? Repo { get; set; }

    public string? AssetRegex { get; set; }

    public bool? IncludePrerelease { get; set; }

    /// <summary>api：入口请求方法（GET/POST，缺省 GET）。</summary>
    public string? Method { get; set; }

    /// <summary>api：POST 请求体原文（JSON）。</summary>
    public string? Body { get; set; }

    /// <summary>api / direct：附加请求头（如 Origin / Referer / Content-Type）。</summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>api：从入口响应文本提取下载地址的正则（第 1 个捕获组为直链）。</summary>
    public string? ExtractRegex { get; set; }

    public string? PackageId { get; set; }

    public string? FileName { get; set; }

    public string? FileNameRegex { get; set; }

    /// <summary>期望下载文件的 SHA-256（64 位十六进制）；scoop 引导脚本强制要求，直链配置后强制校验。</summary>
    public string? Sha256 { get; set; }

    public string? Command { get; set; }

    public string? FallbackCommand { get; set; }

    public List<string> Args { get; set; } = [];

    public List<string> FallbackArgs { get; set; } = [];
}

/// <summary>安装器定义。</summary>
public sealed class InstallDefinition
{
    /// <summary>exe / msi / msix / winget / command / uvTool / zip / manual / interactive / manualDownload / manualImport / powershellBundle / scoop。</summary>
    public string? Kind { get; set; }

    public string? Args { get; set; }

    public List<string> Arguments { get; set; } = [];

    public List<int> SuccessExitCodes { get; set; } = [];

    public int? TimeoutMinutes { get; set; }

    /// <summary>powershellBundle 依次执行的包内脚本。</summary>
    public List<BundleScriptDefinition> Scripts { get; set; } = [];

    /// <summary>scoop：依次为 [本体源, main bucket 源] 引用的镜像组，安装时实测选优。</summary>
    public List<string> SourceMirrorGroups { get; set; } = [];

    /// <summary>install.kind: zip 可选：解压完成后运行的包内相对 .exe 路径（如官方压缩包内安装器）。</summary>
    public string? EntryFile { get; set; }
}

/// <summary>包管理器卸载定义：包名作为独立参数传给进程执行器，不拼 shell 命令行。</summary>
public sealed class SoftwareUninstallDefinition
{
    /// <summary>卸载通道：pip / uvTool。</summary>
    public string? Kind { get; set; }

    /// <summary>包名（如 uv、ww-manager），禁止以短横线开头或含空白。</summary>
    public string? PackageName { get; set; }
}

/// <summary>压缩包内 PowerShell 脚本执行定义。</summary>
public sealed class BundleScriptDefinition
{
    public string? File { get; set; }

    public List<string> Args { get; set; } = [];
}

/// <summary>加载、校验并索引软件目录清单。</summary>
public static class SoftwareCatalogManifestLoader
{
    private static readonly Regex IdRegex = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.Compiled);

    private static readonly HashSet<string> DownloadTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "githubRelease", "direct", "api", "winget", "command", "manual", "local"
    };

    private static readonly HashSet<string> InstallKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "msi", "msix", "winget", "command", "uvTool", "pip", "zip", "userBinZip", "manual", "interactive", "manualDownload", "manualImport", "powershellBundle", "scoop"
    };

    private static readonly Regex ConfigKeyRegex = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$", RegexOptions.Compiled);

    private static readonly Regex PipConfigKeyRegex = new(@"^[A-Za-z0-9_-]+\.[A-Za-z0-9_.-]{1,63}$", RegexOptions.Compiled);

    private static readonly Regex UninstallPackageRegex = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.Compiled);

    private static readonly Regex Sha256Regex = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

    private static readonly Regex ApiHeaderNameRegex = new("^[A-Za-z0-9-]+$", RegexOptions.Compiled);

    private static readonly HashSet<string> ForbiddenApiHeaders = new(StringComparer.OrdinalIgnoreCase) { "Host", "Content-Length" };

    private static readonly HashSet<string> UninstallKinds = new(StringComparer.OrdinalIgnoreCase) { "pip", "uvTool" };

    private static readonly HashSet<string> PwshCompletionTools = new(StringComparer.OrdinalIgnoreCase) { "uv", "pip", "ww" };

    private static readonly HashSet<string> SourceMirrorGroupKinds = new(StringComparer.OrdinalIgnoreCase) { "gitRepo", "pypiIndex" };

    private static readonly HashSet<string> CommandWhitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "uv", "pwsh", "powershell.exe"
    };

    /// <summary>download.type 与 install.kind 的兼容白名单（fail-closed：未知组合一律拒绝；direct 下载文件不由 command 执行器消费，故不放行 direct→command）。</summary>
    private static readonly Dictionary<string, HashSet<string>> CompatibleInstallKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["githubRelease"] = new(StringComparer.OrdinalIgnoreCase) { "exe", "msi", "msix", "zip", "userBinZip", "powershellBundle", "manualDownload", "manualImport" },
        ["api"] = new(StringComparer.OrdinalIgnoreCase) { "exe", "msi", "msix", "zip", "userBinZip", "powershellBundle", "manualDownload", "manualImport" },
        ["direct"] = new(StringComparer.OrdinalIgnoreCase) { "exe", "msi", "msix", "zip", "userBinZip", "powershellBundle", "manualDownload", "manualImport", "scoop" },
        ["winget"] = new(StringComparer.OrdinalIgnoreCase) { "winget" },
        ["command"] = new(StringComparer.OrdinalIgnoreCase) { "command", "uvTool", "pip" },
        ["manual"] = new(StringComparer.OrdinalIgnoreCase) { "manual", "interactive" },
        ["local"] = new(StringComparer.OrdinalIgnoreCase) { "exe", "msi", "zip", "manualDownload", "manualImport" }
    };

    /// <summary>加载并校验清单。</summary>
    public static SoftwareCatalogDocument Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new SoftwareCatalogException($"软件目录清单不存在：{path}");
        }

        SoftwareCatalogDocument? document;
        try
        {
            var deserializer = new YamlDotNet.Serialization.DeserializerBuilder()
                .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.CamelCaseNamingConvention.Instance)
                .WithDuplicateKeyChecking()
                .Build();
            using var reader = File.OpenText(path);
            document = deserializer.Deserialize<SoftwareCatalogDocument>(reader);
        }
        catch (YamlDotNet.Core.YamlException exception)
        {
            throw new SoftwareCatalogException($"软件目录清单 YAML 解析失败：{exception.Message}", exception);
        }

        if (document is null)
        {
            throw new SoftwareCatalogException("软件目录清单内容为空。");
        }

        Validate(document);
        return document;
    }

    private static void Validate(SoftwareCatalogDocument document)
    {
        Require(document.SchemaVersion == 1, "schemaVersion 必须为 1。");
        Require(string.Equals(document.Kind, "desktopops.software-catalog", StringComparison.Ordinal), "kind 必须为 desktopops.software-catalog。");
        Require(document.Metadata is not null, "metadata 不能为空。");
        Require(!string.IsNullOrWhiteSpace(document.Metadata!.Id), "metadata.id 不能为空。");
        Require(document.Metadata.RequiresApproval == true, "metadata.requiresApproval 必须为 true。");
        Require(document.Items.Count > 0, "items 不能为空。");

        var invalidTimeouts = new List<string>();
        foreach (var item in document.Items)
        {
            if (item.Install?.TimeoutMinutes is int minutes && (minutes < 1 || minutes > 240))
            {
                invalidTimeouts.Add((item.Id ?? "(缺少 id)") + ": " + minutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        if (invalidTimeouts.Count > 0)
        {
            throw new SoftwareCatalogException(
                "items.install.timeoutMinutes 必须在 1-240：" + string.Join("；", invalidTimeouts) + "。请修改清单后重试。");
        }

        var mirrorGroupIds = new HashSet<string>(StringComparer.Ordinal);
        var mirrorGroupsById = new Dictionary<string, SourceMirrorGroupDefinition>(StringComparer.Ordinal);
        if (document.RoutePolicy is { } policy)
        {
            Require(policy.ProbeTimeoutMilliseconds is > 100 and <= 60000, "routePolicy.probeTimeoutMilliseconds 必须在 101-60000。");
            Require(policy.ProbeBytes is null or (>= 1024 and <= 1048576), "routePolicy.probeBytes 必须在 1024-1048576。");
            Require(policy.LatencyWeight is >= 0 and <= 1, "routePolicy.latencyWeight 必须在 0-1。");
            Require(policy.ThroughputWeight is >= 0 and <= 1, "routePolicy.throughputWeight 必须在 0-1。");
            Require(policy.LatencyWeight is not null && policy.ThroughputWeight is not null
                && Math.Abs(policy.LatencyWeight.Value + policy.ThroughputWeight.Value - 1) < 0.0001
                || policy.LatencyWeight is null && policy.ThroughputWeight is null,
                "routePolicy.latencyWeight 与 throughputWeight 之和必须为 1。");
            Require(policy.CacheMinutes is null or (>= 0 and <= 1440), "routePolicy.cacheMinutes 必须在 0-1440。");
            var mirrorIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mirror in policy.GithubMirrors)
            {
                Require(IsId(mirror.Id), "routePolicy.githubMirrors.id 非法：" + mirror.Id);
                Require(mirrorIds.Add(mirror.Id!), "routePolicy.githubMirrors.id 重复：" + mirror.Id);
                Require(mirror.Prefix is not null, "routePolicy.githubMirrors.prefix 不能为空：" + mirror.Id);
                if (mirror.Prefix!.Length > 0)
                {
                    Require(Uri.TryCreate(mirror.Prefix, UriKind.Absolute, out var uri)
                        && uri.Scheme == Uri.UriSchemeHttps
                        && string.IsNullOrEmpty(uri.UserInfo),
                        "routePolicy.githubMirrors.prefix 必须为不含用户名密码的 HTTPS 绝对地址：" + mirror.Id);
                }
            }

            foreach (var mirror in policy.Mirrors)
            {
                Require(IsId(mirror.Id), "routePolicy.mirrors.id 非法：" + mirror.Id);
                Require(mirrorIds.Add(mirror.Id!), "routePolicy.mirrors.id 重复：" + mirror.Id);
                Require(!string.IsNullOrWhiteSpace(mirror.Prefix), "routePolicy.mirrors.prefix 不能为空：" + mirror.Id);
                Require(Uri.TryCreate(mirror.Prefix, UriKind.Absolute, out var uri)
                    && uri.Scheme == Uri.UriSchemeHttps
                    && string.IsNullOrEmpty(uri.UserInfo),
                    "routePolicy.mirrors.prefix 必须为不含用户名密码的 HTTPS 绝对地址：" + mirror.Id);
                foreach (var host in mirror.Hosts)
                {
                    Require(!string.IsNullOrWhiteSpace(host) && !host.Contains('/') && !host.Contains(':'),
                        "routePolicy.mirrors.hosts 必须为主机名：" + mirror.Id);
                }
            }

            foreach (var group in policy.SourceMirrorGroups)
            {
                Require(IsId(group.Id), "routePolicy.sourceMirrorGroups.id 非法：" + group.Id);
                Require(mirrorGroupIds.Add(group.Id!), "routePolicy.sourceMirrorGroups.id 重复：" + group.Id);
                mirrorGroupsById[group.Id!] = group;
                Require(!string.IsNullOrWhiteSpace(group.Kind) && SourceMirrorGroupKinds.Contains(group.Kind!),
                    "routePolicy.sourceMirrorGroups.kind 非法（仅允许 gitRepo / pypiIndex）：" + group.Id);
                Require(group.Candidates.Count > 0, "routePolicy.sourceMirrorGroups.candidates 不能为空：" + group.Id);
                var candidateIds = new HashSet<string>(StringComparer.Ordinal);
                var officialCount = 0;
                var mirrorCount = 0;
                foreach (var candidate in group.Candidates)
                {
                    Require(IsId(candidate.Id), "sourceMirrorGroups.candidates.id 非法：" + candidate.Id);
                    Require(candidateIds.Add(candidate.Id!), "sourceMirrorGroups.candidates.id 重复：" + group.Id + "/" + candidate.Id);
                    Require(Uri.TryCreate(candidate.Url, UriKind.Absolute, out var candidateUri)
                        && candidateUri.Scheme == Uri.UriSchemeHttps
                        && string.IsNullOrEmpty(candidateUri.UserInfo),
                        $"sourceMirrorGroups 候选 url 必须为不含用户名密码的 HTTPS 绝对地址：{group.Id}/{candidate.Id}");
                    if (!string.IsNullOrWhiteSpace(candidate.ZipUrl))
                    {
                        Require(Uri.TryCreate(candidate.ZipUrl, UriKind.Absolute, out var zipUri)
                            && zipUri.Scheme == Uri.UriSchemeHttps
                            && string.IsNullOrEmpty(zipUri.UserInfo),
                            $"sourceMirrorGroups 候选 zipUrl 必须为不含用户名密码的 HTTPS 绝对地址：{group.Id}/{candidate.Id}");
                    }

                    if (!string.IsNullOrWhiteSpace(candidate.ProbeUrl))
                    {
                        Require(Uri.TryCreate(candidate.ProbeUrl, UriKind.Absolute, out var probeUri)
                            && probeUri.Scheme == Uri.UriSchemeHttps
                            && string.IsNullOrEmpty(probeUri.UserInfo),
                            $"sourceMirrorGroups 候选 probeUrl 必须为不含用户名密码的 HTTPS 绝对地址：{group.Id}/{candidate.Id}");
                    }

                    if (candidate.Official == true)
                    {
                        officialCount++;
                    }
                    else
                    {
                        mirrorCount++;
                    }
                }

                Require(officialCount == 1, "routePolicy.sourceMirrorGroups 每组必须恰有一个 official: true 兜底候选：" + group.Id);
                Require(mirrorCount >= 1, "routePolicy.sourceMirrorGroups 每组至少需要一个非官方镜像候选：" + group.Id);
            }
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var byId = new Dictionary<string, SoftwareItemDefinition>(StringComparer.Ordinal);
        foreach (var item in document.Items)
        {
            Require(IsId(item.Id), "items.id 非法：" + item.Id);
            Require(ids.Add(item.Id!), "items.id 重复：" + item.Id);
            byId[item.Id!] = item;
            Require(!string.IsNullOrWhiteSpace(item.Name), "items.name 不能为空：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Publisher), "items.publisher 不能为空：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Version), "items.version 不能为空：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Category), "items.category 不能为空：" + item.Id);
            Require(item.Phase is >= 0 and <= 6, "items.phase 必须在 0-6：" + item.Id);
            Require(item.Order is null or >= 0, "items.order 必须为非负整数：" + item.Id);

            var isDev = item.IsDeveloperTool == true;
            if (isDev)
            {
                Require(item.Phase >= 6, "开发工具必须排在 P6 开发工具：" + item.Id);
                Require(item.DefaultSelected != true, "开发工具不能默认勾选：" + item.Id);
            }

            ValidateDownload(item, mirrorGroupIds, mirrorGroupsById);
            ValidateUninstall(item);
            ValidatePostInstall(item, mirrorGroupIds, mirrorGroupsById);
            ValidateDetect(item);
        }

        foreach (var item in document.Items)
        {
            foreach (var dependency in item.DependsOn)
            {
                Require(byId.ContainsKey(dependency), $"items.dependsOn 引用了不存在的软件：{item.Id} -> {dependency}");
                Require(!string.Equals(dependency, item.Id, StringComparison.Ordinal), "items.dependsOn 不能依赖自身：" + item.Id);
            }

            foreach (var trigger in item.AutoSelectWith)
            {
                Require(byId.ContainsKey(trigger), $"items.autoSelectWith 引用了不存在的软件：{item.Id} <- {trigger}");
            }
        }

        ValidateAcyclic(document.Items, byId);
    }

    private static void ValidateDownload(
        SoftwareItemDefinition item,
        HashSet<string> mirrorGroupIds,
        Dictionary<string, SourceMirrorGroupDefinition> mirrorGroupsById)
    {
        var download = item.Download;
        Require(download is not null && download.Type is not null && DownloadTypes.Contains(download.Type),
            "items.download.type 非法：" + item.Id);
        if (!string.IsNullOrWhiteSpace(download!.Sha256))
        {
            Require(Sha256Regex.IsMatch(download.Sha256!), "items.download.sha256 必须为 64 位十六进制：" + item.Id);
        }

        var type = download!.Type!;
        switch (type.ToLowerInvariant())
        {
            case "githubrelease":
                Require(!string.IsNullOrWhiteSpace(download.Repo) && download.Repo!.Count(c => c == '/') == 1,
                    "githubRelease.repo 必须为 owner/repo：" + item.Id);
                Require(!string.IsNullOrWhiteSpace(download.AssetRegex), "githubRelease.assetRegex 不能为空：" + item.Id);
                try
                {
                    _ = new Regex(download.AssetRegex!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
                catch (ArgumentException)
                {
                    throw new SoftwareCatalogException("githubRelease.assetRegex 非法：" + item.Id);
                }

                foreach (var template in download.Urls)
                {
                    Require(template.Contains("{tag}", StringComparison.Ordinal)
                        || template.Contains("{asset}", StringComparison.Ordinal),
                        "githubRelease.urls 模板必须至少包含 {tag} 或 {asset} 占位符：" + item.Id);
                    var sample = template
                        .Replace("{tag}", "1.0.0", StringComparison.Ordinal)
                        .Replace("{asset}", "asset.exe", StringComparison.Ordinal);
                    Require(sample.IndexOfAny(['{', '}']) < 0,
                        "githubRelease.urls 模板包含不支持的占位符：" + item.Id);
                    Require(Uri.TryCreate(sample, UriKind.Absolute, out var templateUri)
                        && templateUri.Scheme == Uri.UriSchemeHttps
                        && string.IsNullOrEmpty(templateUri.UserInfo),
                        "githubRelease.urls 模板必须为不含用户名密码的 HTTPS 绝对地址：" + item.Id);
                }

                break;
            case "direct":
                var urls = new List<string>();
                if (!string.IsNullOrWhiteSpace(download.Url))
                {
                    urls.Add(download.Url!);
                }

                urls.AddRange(download.Urls);
                Require(urls.Count > 0, "direct 来源至少需要一个 url：" + item.Id);
                foreach (var url in urls)
                {
                    Require(url.IndexOfAny(['{', '}']) < 0, "direct 来源 url 不能包含占位符：" + item.Id);
                    Require(Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        && uri.Scheme == Uri.UriSchemeHttps
                        && string.IsNullOrEmpty(uri.UserInfo),
                        "direct 来源 url 必须为不含用户名密码的 HTTPS：" + item.Id);
                }

                Require(download.Headers.Count <= 10, "direct.headers 最多 10 项：" + item.Id);
                foreach (var pair in download.Headers)
                {
                    Require(ApiHeaderNameRegex.IsMatch(pair.Key), "direct.headers 名称非法：" + item.Id);
                    Require(!ForbiddenApiHeaders.Contains(pair.Key), "direct.headers 禁止设置 Host / Content-Length：" + item.Id);
                    Require(pair.Value is not null && !pair.Value.Contains('\r') && !pair.Value.Contains('\n') && !pair.Value.Contains('{'),
                        "direct.headers 值不能包含换行或模板占位符：" + item.Id + " -> " + pair.Key);
                }

                break;
            case "api":
                ValidateApiDownload(item, download);
                break;
            case "winget":
                Require(!string.IsNullOrWhiteSpace(download.PackageId), "winget.packageId 不能为空：" + item.Id);
                break;
            case "command":
                Require(IsAllowedCommand(download.Command),
                    "command.command 不在白名单（仅允许 python / uv / pwsh / powershell.exe）：" + item.Id);
                if (!string.IsNullOrWhiteSpace(download.FallbackCommand))
                {
                    Require(IsAllowedCommand(download.FallbackCommand),
                        "command.fallbackCommand 不在白名单（仅允许 python / uv / pwsh / powershell.exe）：" + item.Id);
                }

                break;
            case "manual":
                if (!string.IsNullOrWhiteSpace(download.Url))
                {
                    Require(Uri.TryCreate(download.Url, UriKind.Absolute, out var uri)
                        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                        && string.IsNullOrEmpty(uri.UserInfo),
                        "manual.url 必须为不含用户名密码的绝对 HTTP(S) 地址：" + item.Id);
                }

                break;
            case "local":
                Require(!string.IsNullOrWhiteSpace(download.FileNameRegex), "local.fileNameRegex 不能为空：" + item.Id);
                try
                {
                    _ = new Regex(download.FileNameRegex!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
                catch (ArgumentException)
                {
                    throw new SoftwareCatalogException("local.fileNameRegex 非法：" + item.Id);
                }

                break;
        }

        var install = item.Install;
        Require(install is not null && install.Kind is not null && InstallKinds.Contains(install.Kind),
            "items.install.kind 非法：" + item.Id);
        Require(CompatibleInstallKinds.TryGetValue(type, out var compatibleKinds)
            && compatibleKinds.Contains(install!.Kind!),
            $"items.download.type 与 install.kind 不兼容：{item.Id}（{type} -> {install!.Kind}）");
        Require(install!.SuccessExitCodes.Count > 0, "items.install.successExitCodes 不能为空：" + item.Id);
        Require(install.SuccessExitCodes.All(code => code is >= 0 and <= 2_147_483_647),
            "items.install.successExitCodes 非法：" + item.Id);
        Require(install.TimeoutMinutes is null or (>= 1 and <= 240), "items.install.timeoutMinutes 必须在 1-240：" + item.Id);
        if (string.Equals(install.Kind, "powershellBundle", StringComparison.OrdinalIgnoreCase))
        {
            Require(install.Scripts.Count > 0, "powershellBundle.scripts 不能为空：" + item.Id);
            foreach (var script in install.Scripts)
            {
                Require(!string.IsNullOrWhiteSpace(script.File)
                    && !Path.IsPathRooted(script.File!)
                    && !script.File!.Split('/', '\\').Contains("..")
                    && script.File.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase),
                    "powershellBundle.scripts.file 必须为包内相对 .ps1 路径：" + item.Id);
            }
        }

        if (install!.EntryFile is not null)
        {
            Require(string.Equals(install.Kind, "zip", StringComparison.OrdinalIgnoreCase),
                "install.entryFile 仅支持 install.kind: zip：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(install.EntryFile)
                && !Path.IsPathRooted(install.EntryFile)
                && !install.EntryFile.Split('/', '\\').Contains("..")
                && install.EntryFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                "install.entryFile 必须为包内相对 .exe 路径且不能包含 ..：" + item.Id);
        }

        if (string.Equals(install.Kind, "scoop", StringComparison.OrdinalIgnoreCase))
        {
            Require(string.Equals(item.Download?.Type, "direct", StringComparison.OrdinalIgnoreCase),
                "scoop kind 需搭配 download.type: direct 的官方 install.ps1：" + item.Id);
            Require(install.SourceMirrorGroups.Count == 2,
                "scoop kind 需要两个 sourceMirrorGroups（依次为 [本体源, main bucket 源]）：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Download?.Sha256),
                "scoop kind 必须为官方 install.ps1 配置 download.sha256（固定脚本内容）：" + item.Id);
        }

        if (string.Equals(install.Kind, "pip", StringComparison.OrdinalIgnoreCase))
        {
            Require(string.Equals(item.Download?.Type, "command", StringComparison.OrdinalIgnoreCase),
                "pip kind 需搭配 download.type: command 的 pip 命令：" + item.Id);
            Require(install.SourceMirrorGroups.Count > 0,
                "pip kind 至少需要一个 sourceMirrorGroups（pip 索引镜像组）：" + item.Id);
        }

        foreach (var groupId in install.SourceMirrorGroups)
        {
            Require(mirrorGroupIds.Contains(groupId),
                $"items.install.sourceMirrorGroups 引用了不存在的镜像组：{item.Id} -> {groupId}");
        }

        if (string.Equals(install.Kind, "scoop", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var groupId in install.SourceMirrorGroups)
            {
                Require(string.Equals(mirrorGroupsById[groupId].Kind, "gitRepo", StringComparison.OrdinalIgnoreCase),
                    $"scoop 的 sourceMirrorGroups 必须引用 gitRepo 镜像组：{item.Id} -> {groupId}");
            }
        }
        else if (string.Equals(install.Kind, "pip", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(install.Kind, "uvTool", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var groupId in install.SourceMirrorGroups)
            {
                Require(string.Equals(mirrorGroupsById[groupId].Kind, "pypiIndex", StringComparison.OrdinalIgnoreCase),
                    $"{install.Kind} 的 sourceMirrorGroups 必须引用 pypiIndex 镜像组：{item.Id} -> {groupId}");
            }
        }
    }

    private static void ValidateApiDownload(SoftwareItemDefinition item, DownloadDefinition download)
    {
        Require(!string.IsNullOrWhiteSpace(download.Url), "api.url 不能为空：" + item.Id);
        string expanded;
        try
        {
            expanded = SoftwareApiDownloadTemplate.Validate(download.Url!);
        }
        catch (FormatException exception)
        {
            throw new SoftwareCatalogException("api.url 模板非法（" + exception.Message + "）：" + item.Id, exception);
        }

        Require(Uri.TryCreate(expanded, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo),
            "api.url 必须为不含用户名密码的 HTTPS 绝对地址：" + item.Id);

        var method = download.Method?.Trim();
        Require(string.IsNullOrWhiteSpace(method)
            || string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            || string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase),
            "api.method 仅支持 GET / POST：" + item.Id);
        var isPost = string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase);
        if (!isPost)
        {
            Require(string.IsNullOrWhiteSpace(download.Body), "api.body 仅在 method: POST 时允许配置：" + item.Id);
        }
        else
        {
            Require(download.Body is null || download.Body.Length <= 4096, "api.body 长度不能超过 4096：" + item.Id);
        }

        Require(download.Headers.Count <= 10, "api.headers 最多 10 项：" + item.Id);
        foreach (var pair in download.Headers)
        {
            Require(ApiHeaderNameRegex.IsMatch(pair.Key), "api.headers 名称非法：" + item.Id + " -> " + pair.Key);
            Require(!ForbiddenApiHeaders.Contains(pair.Key), "api.headers 禁止设置 Host / Content-Length：" + item.Id + " -> " + pair.Key);
            Require(pair.Value is not null && !pair.Value.Contains('\r') && !pair.Value.Contains('\n'),
                "api.headers 值不能包含换行：" + item.Id + " -> " + pair.Key);
            try
            {
                _ = SoftwareApiDownloadTemplate.Validate(pair.Value!);
            }
            catch (FormatException exception)
            {
                throw new SoftwareCatalogException(
                    "api.headers 模板非法（" + exception.Message + "）：" + item.Id + " -> " + pair.Key, exception);
            }
        }

        Require(!string.IsNullOrWhiteSpace(download.ExtractRegex), "api.extractRegex 不能为空：" + item.Id);
        Regex extractRegex;
        try
        {
            extractRegex = new Regex(download.ExtractRegex!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        catch (ArgumentException)
        {
            throw new SoftwareCatalogException("api.extractRegex 非法：" + item.Id);
        }

        Require(extractRegex.GetGroupNumbers().Length > 1, "api.extractRegex 必须至少包含一个捕获组：" + item.Id);
    }

    private static bool IsAllowedCommand(string? command)
        => !string.IsNullOrWhiteSpace(command)
            && command.IndexOfAny(['/', '\\', ' ', '\t', '\r', '\n', '"']) < 0
            && CommandWhitelist.Contains(command);

    private static void ValidateUninstall(SoftwareItemDefinition item)
    {
        if (item.Uninstall is not { } uninstall)
        {
            return;
        }

        Require(!string.IsNullOrWhiteSpace(uninstall.Kind) && UninstallKinds.Contains(uninstall.Kind!),
            "items.uninstall.kind 仅支持 pip / uvTool：" + item.Id);
        Require(!string.IsNullOrWhiteSpace(uninstall.PackageName) && UninstallPackageRegex.IsMatch(uninstall.PackageName!),
            "items.uninstall.packageName 非法（仅允许字母数字开头的包名，不含空白或前导短横线）：" + item.Id);
        Require(!string.Equals(item.Install?.Kind, "scoop", StringComparison.OrdinalIgnoreCase),
            "Scoop 本体条目不支持包管理器自动卸载（避免连带删除全部 Scoop 应用），请只写手动卸载说明：" + item.Id);

        var kind = uninstall.Kind!.ToLowerInvariant();
        var commandArgs = item.Download?.Args is { Count: > 0 } downloadArgs
            ? downloadArgs
            : (item.Install?.Arguments ?? []);
        if (kind == "pip")
        {
            Require(string.Equals(item.Install?.Kind, "pip", StringComparison.OrdinalIgnoreCase),
                "items.uninstall.kind 为 pip 时 install.kind 必须为 pip：" + item.Id);
            var installIndex = commandArgs.FindIndex(static arg =>
                string.Equals(arg, "install", StringComparison.OrdinalIgnoreCase));
            var hasPackage = installIndex >= 0
                && commandArgs.Skip(installIndex + 1).Any(arg =>
                    !arg.StartsWith('-') && string.Equals(arg, uninstall.PackageName, StringComparison.OrdinalIgnoreCase));
            Require(hasPackage,
                $"items.uninstall.packageName 与 pip install 命令中的包名不一致（卸载：{uninstall.PackageName}）：{item.Id}");
        }
        else if (kind == "uvtool")
        {
            Require(string.Equals(item.Install?.Kind, "uvTool", StringComparison.OrdinalIgnoreCase),
                "items.uninstall.kind 为 uvTool 时 install.kind 必须为 uvTool：" + item.Id);
            var command = item.Download?.Command;
            Require(!string.IsNullOrWhiteSpace(command)
                && string.Equals(
                    Path.GetFileNameWithoutExtension(command),
                    "uv",
                    StringComparison.OrdinalIgnoreCase),
                "items.uninstall.kind 为 uvTool 时 download.command 必须为 uv：" + item.Id);
            var shapeValid = commandArgs.Count >= 3
                && string.Equals(commandArgs[0], "tool", StringComparison.OrdinalIgnoreCase)
                && string.Equals(commandArgs[1], "install", StringComparison.OrdinalIgnoreCase);
            var installedName = shapeValid ? commandArgs[2] : "(无法解析)";
            Require(shapeValid
                && string.Equals(commandArgs[2], uninstall.PackageName, StringComparison.OrdinalIgnoreCase),
                $"items.uninstall.packageName 与 uv tool install 命令中的包名不一致（安装包：{installedName}，卸载：{uninstall.PackageName}）：{item.Id}");
        }
    }

    private static void ValidatePostInstall(
        SoftwareItemDefinition item,
        HashSet<string> mirrorGroupIds,
        Dictionary<string, SourceMirrorGroupDefinition> mirrorGroupsById)
    {
        if (item.PostInstall is not { } postInstall)
        {
            return;
        }

        foreach (var rename in postInstall.DesktopShortcutRenames)
        {
            Require(!string.IsNullOrWhiteSpace(rename.From) && !string.IsNullOrWhiteSpace(rename.To),
                "items.postInstall.desktopShortcutRenames 的 from/to 不能为空：" + item.Id);
            Require(!string.Equals(rename.From, rename.To, StringComparison.Ordinal),
                "items.postInstall.desktopShortcutRenames 的 from 与 to 不能相同：" + item.Id);
            Require(!rename.From!.Contains('\\') && !rename.From.Contains('/') && !rename.From.Contains(':')
                && !rename.To!.Contains('\\') && !rename.To.Contains('/') && !rename.To.Contains(':'),
                "items.postInstall.desktopShortcutRenames 不能包含路径分隔符：" + item.Id);
        }

        foreach (var mirror in postInstall.SourceMirrors)
        {
            Require(!string.IsNullOrWhiteSpace(mirror.Group) && mirrorGroupIds.Contains(mirror.Group!),
                $"items.postInstall.sourceMirrors 引用了不存在的镜像组：{item.Id} -> {mirror.Group}");
            Require(!string.IsNullOrWhiteSpace(mirror.ConfigKey) || !string.IsNullOrWhiteSpace(mirror.Bucket) || !string.IsNullOrWhiteSpace(mirror.PipConfigKey),
                "items.postInstall.sourceMirrors 至少需要 configKey、bucket 或 pipConfigKey：" + item.Id);
            if (!string.IsNullOrWhiteSpace(mirror.ConfigKey) || !string.IsNullOrWhiteSpace(mirror.Bucket))
            {
                Require(string.Equals(mirrorGroupsById[mirror.Group!].Kind, "gitRepo", StringComparison.OrdinalIgnoreCase),
                    $"items.postInstall.sourceMirrors 的 configKey / bucket 必须引用 gitRepo 镜像组：{item.Id} -> {mirror.Group}");
            }

            if (!string.IsNullOrWhiteSpace(mirror.PipConfigKey))
            {
                Require(string.Equals(mirrorGroupsById[mirror.Group!].Kind, "pypiIndex", StringComparison.OrdinalIgnoreCase),
                    $"items.postInstall.sourceMirrors 的 pipConfigKey 必须引用 pypiIndex 镜像组：{item.Id} -> {mirror.Group}");
            }

            if (!string.IsNullOrWhiteSpace(mirror.ConfigKey))
            {
                Require(ConfigKeyRegex.IsMatch(mirror.ConfigKey!), "items.postInstall.sourceMirrors.configKey 非法：" + item.Id);
            }

            if (!string.IsNullOrWhiteSpace(mirror.Bucket))
            {
                Require(IsId(mirror.Bucket), "items.postInstall.sourceMirrors.bucket 非法：" + item.Id);
            }

            if (!string.IsNullOrWhiteSpace(mirror.PipConfigKey))
            {
                Require(PipConfigKeyRegex.IsMatch(mirror.PipConfigKey!), "items.postInstall.sourceMirrors.pipConfigKey 需为 section.option 形式：" + item.Id);
            }
        }

        if (postInstall.PwshCompletion is { } pwsh)
        {
            Require(pwsh.ZshStyle == true || pwsh.Tools.Count > 0,
                "items.postInstall.pwshCompletion 至少需要 zshStyle 或 tools：" + item.Id);
            foreach (var tool in pwsh.Tools)
            {
                Require(!string.IsNullOrWhiteSpace(tool) && PwshCompletionTools.Contains(tool),
                    $"items.postInstall.pwshCompletion.tools 仅支持 uv/pip/ww：{item.Id} -> {tool}");
            }
        }
    }

    private static void ValidateDetect(SoftwareItemDefinition item)
    {
        if (item.Detect is not { } detect)
        {
            return;
        }

        foreach (var pattern in detect.DisplayNamePatterns.Concat(detect.PublisherPatterns))
        {
            Require(!string.IsNullOrWhiteSpace(pattern), "items.detect 的正则不能为空：" + item.Id);
            try
            {
                _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException)
            {
                throw new SoftwareCatalogException("items.detect 正则非法：" + item.Id);
            }
        }

        Require(detect.AppxName is null or { Length: > 0 }, "items.detect.appxName 不能为空：" + item.Id);
        foreach (var path in detect.FilePaths)
        {
            Require(!string.IsNullOrWhiteSpace(path) && !path!.Split('/', '\\').Contains(".."),
                "items.detect.filePaths 不能为空且不能包含上级路径：" + item.Id);
        }
    }

    private static void ValidateAcyclic(
        IReadOnlyList<SoftwareItemDefinition> items,
        Dictionary<string, SoftwareItemDefinition> byId)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            Visit(item.Id!);
        }

        void Visit(string id)
        {
            if (state.TryGetValue(id, out var value))
            {
                if (value == 1)
                {
                    throw new SoftwareCatalogException("items.dependsOn 存在循环依赖：" + id);
                }

                return;
            }

            state[id] = 1;
            if (byId.TryGetValue(id, out var current))
            {
                foreach (var dependency in current.DependsOn)
                {
                    Visit(dependency);
                }
            }

            state[id] = 2;
        }
    }

    private static bool IsId(string? value) => value is not null && IdRegex.IsMatch(value);

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new SoftwareCatalogException(message);
        }
    }
}
