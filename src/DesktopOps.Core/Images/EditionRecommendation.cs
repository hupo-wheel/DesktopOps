using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopOps.Core.Images;

/// <summary>Windows 版本类别（用于默认版本推荐与固件许可证密钥匹配）。</summary>
public enum WindowsEditionKind
{
    /// <summary>未识别。</summary>
    Unknown,

    /// <summary>家庭版（Core / Home / 家庭中文版）。</summary>
    Home,

    /// <summary>专业版（Professional / Pro）。</summary>
    Professional,

    /// <summary>专业工作站版（Pro for Workstations）。</summary>
    ProWorkstation,

    /// <summary>企业版（Enterprise）。</summary>
    Enterprise,

    /// <summary>教育版（Education）。</summary>
    Education,

    /// <summary>IoT 企业版。</summary>
    IoTEnterprise,

    /// <summary>其他 Windows Server 版本。</summary>
    ServerOther,

    /// <summary>Windows Server 标准版。</summary>
    ServerStandard,

    /// <summary>Windows Server 数据中心版。</summary>
    ServerDatacenter
}

/// <summary>镜像的版本族（决定默认版本选择规则）。</summary>
public enum EditionImageFamily
{
    /// <summary>未识别。</summary>
    Unknown,

    /// <summary>消费者版本镜像（含家庭版）。</summary>
    Consumer,

    /// <summary>商业版镜像（含企业版/专业工作站版且不含家庭版）。</summary>
    Business,

    /// <summary>Windows Server 镜像。</summary>
    Server
}

/// <summary>默认版本推荐的依据。</summary>
public enum EditionRecommendationBasis
{
    /// <summary>未自动推荐，需要手动选择。</summary>
    None,

    /// <summary>服务器镜像默认数据中心版（桌面体验）。</summary>
    ServerDefault,

    /// <summary>按固件数字许可证密钥对应版本。</summary>
    LicenseKey,

    /// <summary>OEM 主板默认家庭版。</summary>
    OemHome,

    /// <summary>非 OEM 主板默认专业版。</summary>
    NonOemPro,

    /// <summary>目标版本不在镜像中时的候选回退。</summary>
    CandidateFallback
}

/// <summary>本机主板/固件许可证探测快照（只读结果，不含完整产品密钥）。</summary>
/// <param name="HardwareProbeSucceeded">硬件平台探测是否成功。</param>
/// <param name="FirmwareProbeSucceeded">ACPI 固件表读取是否成功。</param>
/// <param name="IsVirtualMachine">是否为虚拟机环境。</param>
/// <param name="SystemManufacturer">整机制造商。</param>
/// <param name="SystemProduct">整机型号。</param>
/// <param name="BoardManufacturer">主板制造商。</param>
/// <param name="BoardProduct">主板型号。</param>
/// <param name="IsOemBoard">是否判定为 OEM 主板。</param>
/// <param name="OemEvidence">OEM 判定依据说明。</param>
/// <param name="HasSlic">固件是否含 SLIC 表。</param>
/// <param name="HasMsdm">固件是否含 MSDM 表。</param>
/// <param name="LicenseKeyDetected">是否在固件 MSDM 中探测到产品密钥。</param>
/// <param name="ProductKeyLast5">产品密钥末 5 位（用于提示与匹配，不保存完整密钥）。</param>
/// <param name="LicenseKeyEdition">数字许可证密钥对应版本（无法识别时为 Unknown）。</param>
public sealed record HostEditionSnapshot(
    bool HardwareProbeSucceeded,
    bool FirmwareProbeSucceeded,
    bool IsVirtualMachine,
    string SystemManufacturer,
    string SystemProduct,
    string BoardManufacturer,
    string BoardProduct,
    bool IsOemBoard,
    string OemEvidence,
    bool HasSlic,
    bool HasMsdm,
    bool LicenseKeyDetected,
    string? ProductKeyLast5,
    WindowsEditionKind LicenseKeyEdition)
{
    /// <summary>探测失败或不可用时的空快照（按非 OEM、无密钥处理）。</summary>
    public static HostEditionSnapshot Unknown { get; } = new(
        HardwareProbeSucceeded: false,
        FirmwareProbeSucceeded: false,
        IsVirtualMachine: false,
        SystemManufacturer: string.Empty,
        SystemProduct: string.Empty,
        BoardManufacturer: string.Empty,
        BoardProduct: string.Empty,
        IsOemBoard: false,
        OemEvidence: "主板探测失败，按非 OEM 处理",
        HasSlic: false,
        HasMsdm: false,
        LicenseKeyDetected: false,
        ProductKeyLast5: null,
        LicenseKeyEdition: WindowsEditionKind.Unknown);
}

/// <summary>系统版本默认推荐结果。</summary>
/// <param name="Index">推荐索引；需要手动选择时为 null。</param>
/// <param name="Edition">推荐版本类别。</param>
/// <param name="Family">镜像版本族。</param>
/// <param name="Basis">推荐依据。</param>
/// <param name="RequiresManualSelection">是否需要用户手动选择版本。</param>
/// <param name="Message">推荐说明（展示在版本选择页）。</param>
/// <param name="HostSummary">本机主板与固件许可证探测摘要。</param>
public sealed record EditionRecommendationResult(
    ImageIndexInfo? Index,
    WindowsEditionKind Edition,
    EditionImageFamily Family,
    EditionRecommendationBasis Basis,
    bool RequiresManualSelection,
    string Message,
    string HostSummary);

/// <summary>本机主板/固件许可证探测接口（只读，不写入系统、不执行激活）。</summary>
public interface IHostEditionProbe
{
    /// <summary>读取本机硬件平台与固件数字许可证信息；失败时返回空快照。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主机探测快照。</returns>
    Task<HostEditionSnapshot> TryGetAsync(CancellationToken cancellationToken = default);
}

/// <summary>Windows 版本名称/版本类别识别（纯函数）。</summary>
public static partial class WindowsEditionClassifier
{
    /// <summary>识别单个镜像索引的版本类别。</summary>
    /// <param name="index">镜像索引。</param>
    /// <returns>版本类别。</returns>
    public static WindowsEditionKind Classify(ImageIndexInfo? index)
        => index is null
            ? WindowsEditionKind.Unknown
            : Classify(index.Name, index.Edition, index.Description);

    /// <summary>按名称、版本类别与描述识别版本类别。</summary>
    /// <param name="name">显示名称。</param>
    /// <param name="editionId">版本类别 ID（可选）。</param>
    /// <param name="description">描述（可选）。</param>
    /// <returns>版本类别。</returns>
    public static WindowsEditionKind Classify(string? name, string? editionId = null, string? description = null)
    {
        var id = NormalizeId(editionId);
        if (id.Length > 0)
        {
            var byId = ClassifyEditionId(id);
            if (byId != WindowsEditionKind.Unknown)
            {
                return byId;
            }
        }

        var text = ((name ?? string.Empty) + " " + (description ?? string.Empty)).Trim();
        if (text.Length == 0)
        {
            return WindowsEditionKind.Unknown;
        }

        if (ServerImageDetector.IsServerName(name, editionId) || ServerImageDetector.IsServerName(description))
        {
            if (ContainsAny(text, "DataCenter", "数据中心"))
            {
                return WindowsEditionKind.ServerDatacenter;
            }

            return ContainsAny(text, "Standard", "标准版")
                ? WindowsEditionKind.ServerStandard
                : WindowsEditionKind.ServerOther;
        }

        if (ContainsAny(text, "Pro for Workstations", "Pro Workstation", "Professional Workstation", "专业工作站"))
        {
            return WindowsEditionKind.ProWorkstation;
        }

        if (ContainsAny(text, "IoT Enterprise", "IoT企业版", "IoT 企业版"))
        {
            return WindowsEditionKind.IoTEnterprise;
        }

        if (ContainsAny(text, "Enterprise", "企业版"))
        {
            return WindowsEditionKind.Enterprise;
        }

        if (ContainsAny(text, "Education", "教育版"))
        {
            return WindowsEditionKind.Education;
        }

        if (ContainsAny(text, "Home", "Core", "家庭版", "家庭中文版"))
        {
            return WindowsEditionKind.Home;
        }

        if (ContainsAny(text, "Professional", "专业版") || ProWordRegex().IsMatch(text))
        {
            return WindowsEditionKind.Professional;
        }

        return WindowsEditionKind.Unknown;
    }

    private static WindowsEditionKind ClassifyEditionId(string normalizedId)
    {
        if (normalizedId.StartsWith("Server", StringComparison.OrdinalIgnoreCase)
            || normalizedId.StartsWith("WindowsServer", StringComparison.OrdinalIgnoreCase))
        {
            if (normalizedId.Contains("Datacenter", StringComparison.OrdinalIgnoreCase))
            {
                return WindowsEditionKind.ServerDatacenter;
            }

            if (normalizedId.Contains("Standard", StringComparison.OrdinalIgnoreCase))
            {
                return WindowsEditionKind.ServerStandard;
            }

            return WindowsEditionKind.ServerOther;
        }

        return normalizedId.ToUpperInvariant() switch
        {
            "HOME" or "HOMEN" or "HOMESINGLELANGUAGE" or "CORE" or "COREN" or "CORESINGLELANGUAGE"
                or "CORECOUNTRYSPECIFIC" => WindowsEditionKind.Home,
            "PROFESSIONAL" or "PROFESSIONALN" or "PRO" or "PRON" => WindowsEditionKind.Professional,
            "PROFESSIONALWORKSTATION" or "PROFESSIONALWORKSTATIONN" or "PROWORKSTATION"
                or "PROWORKSTATIONN" => WindowsEditionKind.ProWorkstation,
            "ENTERPRISE" or "ENTERPRISEN" or "ENTERPRISES" or "ENTERPRISESN" => WindowsEditionKind.Enterprise,
            "IOTENTERPRISE" or "IOTENTERPRISES" => WindowsEditionKind.IoTEnterprise,
            "EDUCATION" or "EDUCATIONN" => WindowsEditionKind.Education,
            _ => WindowsEditionKind.Unknown
        };
    }

    private static string NormalizeId(string? editionId)
    {
        if (string.IsNullOrWhiteSpace(editionId))
        {
            return string.Empty;
        }

        return new string(editionId.Trim()
            .Where(ch => ch is not (' ' or '-' or '_' or '.'))
            .ToArray());
    }

    private static bool ContainsAny(string text, params string[] keywords)
        => keywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"(?:^|[^A-Za-z])pro(?:$|[^A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProWordRegex();
}

/// <summary>
/// 默认系统版本推荐策略（纯函数）：
/// Server → 数据中心版（桌面体验）；
/// 消费者镜像 → 固件密钥匹配 Home/Pro 优先，否则 OEM→家庭版、非 OEM→专业版；
/// 商业版镜像 → 仅按探测出的固件数字许可证密钥对应版本（Enterprise / ProWorkstation），不做 OEM 推断。
/// </summary>
public static class EditionRecommendationPolicy
{
    /// <summary>识别镜像的版本族。</summary>
    /// <param name="indexes">镜像索引列表。</param>
    /// <param name="isServerHint">镜像版本信息是否已提示为 Server。</param>
    /// <returns>版本族。</returns>
    public static EditionImageFamily DetectFamily(IReadOnlyList<ImageIndexInfo> indexes, bool isServerHint = false)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        if (isServerHint || indexes.Any(ServerImageDetector.IsServerIndex))
        {
            return EditionImageFamily.Server;
        }

        var kinds = indexes.Select(WindowsEditionClassifier.Classify).ToList();
        if (kinds.Any(kind => kind == WindowsEditionKind.Home))
        {
            return EditionImageFamily.Consumer;
        }

        if (kinds.Any(kind => kind is WindowsEditionKind.Enterprise or WindowsEditionKind.ProWorkstation
            or WindowsEditionKind.IoTEnterprise))
        {
            return EditionImageFamily.Business;
        }

        return indexes.Count > 0 ? EditionImageFamily.Consumer : EditionImageFamily.Unknown;
    }

    /// <summary>按镜像索引与本机探测快照给出默认推荐版本。</summary>
    /// <param name="indexes">镜像索引列表。</param>
    /// <param name="isServerImage">镜像版本信息是否已判定为 Windows Server。</param>
    /// <param name="host">本机探测快照（可选；null 按探测失败处理）。</param>
    /// <returns>推荐结果。</returns>
    public static EditionRecommendationResult Recommend(
        IReadOnlyList<ImageIndexInfo> indexes,
        bool isServerImage,
        HostEditionSnapshot? host)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        host ??= HostEditionSnapshot.Unknown;
        var hostSummary = BuildHostSummary(host);
        var family = DetectFamily(indexes, isServerImage);

        if (family == EditionImageFamily.Server)
        {
            var preferred = ServerImageDetector.SelectDatacenterDesktop(indexes);
            return preferred is not null
                ? new EditionRecommendationResult(
                    preferred,
                    WindowsEditionKind.ServerDatacenter,
                    family,
                    EditionRecommendationBasis.ServerDefault,
                    RequiresManualSelection: false,
                    "检测到 Windows Server 镜像，已自动选择“数据中心版（含桌面体验）”。",
                    hostSummary)
                : new EditionRecommendationResult(
                    null,
                    WindowsEditionKind.Unknown,
                    family,
                    EditionRecommendationBasis.None,
                    RequiresManualSelection: true,
                    "检测到 Windows Server 镜像，但未找到“数据中心版（含桌面体验）”，请手动选择要安装的版本。",
                    hostSummary);
        }

        if (family == EditionImageFamily.Business)
        {
            return RecommendBusiness(indexes, host, hostSummary);
        }

        return RecommendConsumer(indexes, host, hostSummary, family);
    }

    /// <summary>生成主板判定与固件许可证探测摘要。</summary>
    /// <param name="host">本机探测快照。</param>
    /// <returns>摘要文本。</returns>
    public static string BuildHostSummary(HostEditionSnapshot host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var board = host.IsOemBoard ? "OEM 主板" : "非 OEM 主板";
        var evidence = string.IsNullOrWhiteSpace(host.OemEvidence)
            ? string.Empty
            : "（" + host.OemEvidence + "）";

        string keyText;
        if (!host.FirmwareProbeSucceeded)
        {
            keyText = "固件许可证探测失败";
        }
        else if (!host.LicenseKeyDetected)
        {
            keyText = host.HasMsdm ? "固件含 MSDM 但未解析到有效产品密钥" : "未探测到固件数字许可证密钥";
        }
        else if (host.LicenseKeyEdition == WindowsEditionKind.Unknown)
        {
            keyText = $"固件密钥尾号 {FormatLast5(host.ProductKeyLast5)}（版本未识别）";
        }
        else
        {
            keyText = $"固件数字许可证密钥：{DisplayName(host.LicenseKeyEdition)}（尾号 {FormatLast5(host.ProductKeyLast5)}）";
        }

        return $"主板判定：{board}{evidence}；{keyText}。";
    }

    /// <summary>版本类别中文显示名。</summary>
    /// <param name="edition">版本类别。</param>
    /// <returns>显示名。</returns>
    public static string DisplayName(WindowsEditionKind edition) => edition switch
    {
        WindowsEditionKind.Home => "家庭版",
        WindowsEditionKind.Professional => "专业版",
        WindowsEditionKind.ProWorkstation => "专业工作站版",
        WindowsEditionKind.Enterprise => "企业版",
        WindowsEditionKind.Education => "教育版",
        WindowsEditionKind.IoTEnterprise => "IoT 企业版",
        WindowsEditionKind.ServerStandard => "标准版",
        WindowsEditionKind.ServerDatacenter => "数据中心版",
        WindowsEditionKind.ServerOther => "服务器版",
        _ => "未识别版本"
    };

    private static EditionRecommendationResult RecommendConsumer(
        IReadOnlyList<ImageIndexInfo> indexes,
        HostEditionSnapshot host,
        string hostSummary,
        EditionImageFamily family)
    {
        var home = FindIndex(indexes, WindowsEditionKind.Home);
        var pro = FindIndex(indexes, WindowsEditionKind.Professional);

        if (host.LicenseKeyDetected)
        {
            if (host.LicenseKeyEdition == WindowsEditionKind.Home && home is not null)
            {
                return Selected(
                    home,
                    WindowsEditionKind.Home,
                    family,
                    EditionRecommendationBasis.LicenseKey,
                    "已按固件数字许可证密钥选择家庭版。",
                    hostSummary);
            }

            if (host.LicenseKeyEdition == WindowsEditionKind.Professional && pro is not null)
            {
                return Selected(
                    pro,
                    WindowsEditionKind.Professional,
                    family,
                    EditionRecommendationBasis.LicenseKey,
                    "已按固件数字许可证密钥选择专业版。",
                    hostSummary);
            }
        }

        if (host.IsOemBoard)
        {
            if (home is not null)
            {
                return Selected(
                    home,
                    WindowsEditionKind.Home,
                    family,
                    EditionRecommendationBasis.OemHome,
                    "检测为 OEM 主板，已按规则选择家庭版。",
                    hostSummary);
            }

            if (pro is not null)
            {
                return Selected(
                    pro,
                    WindowsEditionKind.Professional,
                    family,
                    EditionRecommendationBasis.CandidateFallback,
                    "检测为 OEM 主板，但镜像中没有家庭版，已改选专业版；请确认是否符合预期。",
                    hostSummary);
            }
        }
        else
        {
            if (pro is not null)
            {
                return Selected(
                    pro,
                    WindowsEditionKind.Professional,
                    family,
                    EditionRecommendationBasis.NonOemPro,
                    "检测为非 OEM 主板，已按规则选择专业版。",
                    hostSummary);
            }

            if (home is not null)
            {
                return Selected(
                    home,
                    WindowsEditionKind.Home,
                    family,
                    EditionRecommendationBasis.CandidateFallback,
                    "检测为非 OEM 主板，但镜像中没有专业版，已改选家庭版；请确认是否符合预期。",
                    hostSummary);
            }
        }

        return new EditionRecommendationResult(
            null,
            WindowsEditionKind.Unknown,
            family,
            EditionRecommendationBasis.None,
            RequiresManualSelection: true,
            "镜像中没有可自动推荐的家庭版或专业版，请手动选择要安装的版本。",
            hostSummary);
    }

    private static EditionRecommendationResult RecommendBusiness(
        IReadOnlyList<ImageIndexInfo> indexes,
        HostEditionSnapshot host,
        string hostSummary)
    {
        var enterprise = FindIndex(indexes, WindowsEditionKind.Enterprise);
        var workstation = FindIndex(indexes, WindowsEditionKind.ProWorkstation);

        if (host.LicenseKeyDetected)
        {
            if (host.LicenseKeyEdition == WindowsEditionKind.Enterprise && enterprise is not null)
            {
                return Selected(
                    enterprise,
                    WindowsEditionKind.Enterprise,
                    EditionImageFamily.Business,
                    EditionRecommendationBasis.LicenseKey,
                    "已按固件数字许可证密钥选择企业版。",
                    hostSummary);
            }

            if (host.LicenseKeyEdition == WindowsEditionKind.ProWorkstation && workstation is not null)
            {
                return Selected(
                    workstation,
                    WindowsEditionKind.ProWorkstation,
                    EditionImageFamily.Business,
                    EditionRecommendationBasis.LicenseKey,
                    "已按固件数字许可证密钥选择专业工作站版。",
                    hostSummary);
            }

            if (host.LicenseKeyEdition == WindowsEditionKind.Unknown)
            {
                return Manual(
                    "检测到固件数字许可证密钥但无法识别其版本；商业版镜像不自动推断，请手动选择要安装的版本。",
                    hostSummary);
            }

            var keyName = DisplayName(host.LicenseKeyEdition);
            if (host.LicenseKeyEdition is WindowsEditionKind.Enterprise or WindowsEditionKind.ProWorkstation)
            {
                return Manual(
                    "检测到固件数字许可证密钥为" + keyName + "，但镜像中没有对应版本；请手动选择企业版或专业工作站版。",
                    hostSummary);
            }

            return Manual(
                "检测到固件数字许可证密钥为" + keyName + "（不属于企业版/专业工作站版）；商业版镜像不自动推断，请手动选择要安装的版本。",
                hostSummary);
        }

        var detail = host.HasMsdm
            ? "固件中的数字许可证密钥版本无法识别"
            : "未探测到固件数字许可证密钥";
        return Manual(
            "商业版镜像以固件数字许可证密钥对应版本为准：" + detail + "，不自动推断版本，请手动选择企业版或专业工作站版。",
            hostSummary);
    }

    private static EditionRecommendationResult Selected(
        ImageIndexInfo index,
        WindowsEditionKind edition,
        EditionImageFamily family,
        EditionRecommendationBasis basis,
        string message,
        string hostSummary)
        => new(
            index,
            edition,
            family,
            basis,
            RequiresManualSelection: false,
            message,
            hostSummary);

    private static EditionRecommendationResult Manual(string message, string hostSummary)
        => new(
            null,
            WindowsEditionKind.Unknown,
            EditionImageFamily.Business,
            EditionRecommendationBasis.None,
            RequiresManualSelection: true,
            message,
            hostSummary);

    private static ImageIndexInfo? FindIndex(
        IEnumerable<ImageIndexInfo> indexes,
        WindowsEditionKind kind)
        => indexes.FirstOrDefault(index => WindowsEditionClassifier.Classify(index) == kind);

    private static string FormatLast5(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? "-----"
            : value.Trim().ToUpper(CultureInfo.InvariantCulture);
}
