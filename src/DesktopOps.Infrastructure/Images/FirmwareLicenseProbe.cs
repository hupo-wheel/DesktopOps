using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Processes;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Images;

/// <summary>ACPI 固件表读取结果（只读，不修改固件）。</summary>
/// <param name="ProbeSucceeded">固件表读取是否成功。</param>
/// <param name="HasSlic">是否存在 SLIC 表。</param>
/// <param name="SlicOemId">SLIC 表头中的 OEM ID（可选）。</param>
/// <param name="HasMsdm">是否存在 MSDM 表。</param>
/// <param name="MsdmProductKey">MSDM 表中的 Windows 产品密钥（仅内存中用于匹配，不写入日志）。</param>
public sealed record AcpiFirmwareTables(
    bool ProbeSucceeded,
    bool HasSlic,
    string? SlicOemId,
    bool HasMsdm,
    string? MsdmProductKey)
{
    /// <summary>探测失败。</summary>
    public static AcpiFirmwareTables Failed { get; } = new(false, false, null, false, null);

    /// <summary>读取成功但无 SLIC/MSDM 表。</summary>
    public static AcpiFirmwareTables Empty { get; } = new(true, false, null, false, null);
}

/// <summary>ACPI 固件表解析（纯函数，便于单元测试）。</summary>
public static partial class AcpiFirmwareTableParser
{
    private const int AcpiHeaderLength = 36;

    /// <summary>解析多条原始 ACPI 表，提取 SLIC 与 MSDM 信息。</summary>
    /// <param name="tables">原始表字节（含标准 ACPI 头）。</param>
    /// <returns>解析结果。</returns>
    public static AcpiFirmwareTables ParseTables(IEnumerable<byte[]> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        var hasSlic = false;
        var hasMsdm = false;
        string? slicOemId = null;
        string? productKey = null;

        foreach (var table in tables)
        {
            if (table is null || table.Length < AcpiHeaderLength)
            {
                continue;
            }

            var signature = Encoding.ASCII.GetString(table, 0, 4);
            var declaredLength = BitConverter.ToUInt32(table, 4);
            if (declaredLength < AcpiHeaderLength || declaredLength > table.Length)
            {
                continue;
            }

            var length = (int)declaredLength;
            if (signature == "SLIC")
            {
                hasSlic = true;
                slicOemId ??= BuildSlicOemId(table, length);
            }
            else if (signature == "MSDM")
            {
                hasMsdm = true;
                var body = Encoding.ASCII.GetString(table, AcpiHeaderLength, length - AcpiHeaderLength);
                var match = ProductKeyRegex().Match(body);
                if (match.Success)
                {
                    productKey = match.Value.ToUpperInvariant();
                }
            }
        }

        return new AcpiFirmwareTables(true, hasSlic, slicOemId, hasMsdm, productKey);
    }

    private static string? BuildSlicOemId(byte[] table, int length)
    {
        var oemId = ReadField(table, 10, 6, length);
        var oemTableId = ReadField(table, 16, 8, length);
        var combined = string.Join(" ", new[] { oemId, oemTableId }.Where(value => value.Length > 0));
        return combined.Length == 0 ? null : combined;
    }

    private static string ReadField(byte[] table, int offset, int count, int length)
    {
        if (offset + count > length)
        {
            return string.Empty;
        }

        return Encoding.ASCII.GetString(table, offset, count).Trim('\0', ' ');
    }

    [GeneratedRegex(@"[A-Za-z0-9]{5}(?:-[A-Za-z0-9]{5}){4}", RegexOptions.CultureInvariant)]
    private static partial Regex ProductKeyRegex();
}

/// <summary>ACPI 固件表来源抽象（便于测试替换）。</summary>
public interface IAcpiFirmwareTableSource
{
    /// <summary>读取本机 ACPI 固件表中的 SLIC/MSDM。</summary>
    /// <returns>读取结果。</returns>
    AcpiFirmwareTables Read();
}

/// <summary>
/// 通过 kernel32 的 EnumSystemFirmwareTables / GetSystemFirmwareTable 只读读取 ACPI 的 SLIC 与 MSDM 表。
/// 不写入固件、不调用激活接口。
/// </summary>
public sealed class WindowsAcpiFirmwareTableSource : IAcpiFirmwareTableSource
{
    private const uint AcpiProviderSignature = 0x41435049; // 'ACPI'
    private const uint MsdmTableId = 0x4D44534D; // 'MSDM'
    private const uint SlicTableId = 0x43494C53; // 'SLIC'

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint EnumSystemFirmwareTables(
        uint firmwareTableProviderSignature,
        [Out] byte[]? buffer,
        uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(
        uint firmwareTableProviderSignature,
        uint firmwareTableId,
        [Out] byte[]? buffer,
        uint bufferSize);

    /// <inheritdoc />
    public AcpiFirmwareTables Read()
    {
        try
        {
            var size = EnumSystemFirmwareTables(AcpiProviderSignature, null, 0);
            if (size == 0)
            {
                return AcpiFirmwareTables.Empty;
            }

            var ids = new byte[size];
            var bytesReturned = EnumSystemFirmwareTables(AcpiProviderSignature, ids, size);
            if (bytesReturned == 0 || bytesReturned > size)
            {
                return AcpiFirmwareTables.Failed;
            }

            var tables = new List<byte[]>();
            for (var offset = 0; offset + 4 <= bytesReturned; offset += 4)
            {
                var tableId = BitConverter.ToUInt32(ids, offset);
                if (tableId != MsdmTableId && tableId != SlicTableId)
                {
                    continue;
                }

                var needed = GetSystemFirmwareTable(AcpiProviderSignature, tableId, null, 0);
                if (needed == 0)
                {
                    continue;
                }

                var buffer = new byte[needed];
                var actual = GetSystemFirmwareTable(AcpiProviderSignature, tableId, buffer, needed);
                if (actual == 0 || actual > needed)
                {
                    continue;
                }

                tables.Add(buffer.AsSpan(0, (int)actual).ToArray());
            }

            return AcpiFirmwareTableParser.ParseTables(tables);
        }
        catch (Exception exception) when (
            exception is DllNotFoundException
                or EntryPointNotFoundException
                or BadImageFormatException
                or Win32Exception)
        {
            return AcpiFirmwareTables.Failed;
        }
    }
}

/// <summary>固件许可证密钥 → 版本清单（manifests/oem/license-edition-keys.yaml）。</summary>
public sealed class LicenseEditionKeyManifest
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 oem.license-edition-keys。</summary>
    public string? Kind { get; set; }

    /// <summary>按版本分组的密钥。</summary>
    public List<LicenseEditionKeyGroup> Keys { get; set; } = [];
}

/// <summary>单个版本分组的密钥列表。</summary>
public sealed class LicenseEditionKeyGroup
{
    /// <summary>Windows 版本类别名称（与 WindowsEditionKind 对应，如 Home / Professional / ProWorkstation / Enterprise）。</summary>
    public string? Edition { get; set; }

    /// <summary>该版本的通用/KMS 客户端密钥。</summary>
    public List<string> Keys { get; set; } = [];
}

/// <summary>加载并校验固件许可证密钥版本清单（fail-closed）。</summary>
public static class LicenseEditionKeyLoader
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "oem.license-edition-keys";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>加载清单；文件缺失或格式非法时抛出异常。</summary>
    /// <param name="path">清单路径。</param>
    /// <returns>已校验清单。</returns>
    public static LicenseEditionKeyManifest Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("许可证密钥映射清单不存在。", path);
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>解析并校验清单文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验清单。</returns>
    public static LicenseEditionKeyManifest Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        LicenseEditionKeyManifest? manifest;
        try
        {
            manifest = Deserializer.Deserialize<LicenseEditionKeyManifest>(text);
        }
        catch (YamlException exception)
        {
            throw new InvalidDataException(
                fileLabel + ": 许可证密钥映射清单解析失败：" + exception.Message,
                exception);
        }

        if (manifest is null)
        {
            throw new InvalidDataException(fileLabel + ": 清单内容为空。");
        }

        if (manifest.SchemaVersion != 1)
        {
            throw new InvalidDataException(fileLabel + ": schemaVersion 必须为 1。");
        }

        if (!string.Equals(manifest.Kind, ExpectedKind, StringComparison.Ordinal))
        {
            throw new InvalidDataException(fileLabel + ": kind 必须为 " + ExpectedKind);
        }

        if (manifest.Keys.Count == 0)
        {
            throw new InvalidDataException(fileLabel + ": keys 不能为空。");
        }

        foreach (var group in manifest.Keys)
        {
            if (string.IsNullOrWhiteSpace(group.Edition)
                || !Enum.TryParse<WindowsEditionKind>(group.Edition.Trim(), ignoreCase: true, out var edition)
                || edition == WindowsEditionKind.Unknown)
            {
                throw new InvalidDataException(fileLabel + ": 未知的版本类别：" + group.Edition);
            }

            if (group.Keys.Count == 0)
            {
                throw new InvalidDataException(fileLabel + ": 版本密钥列表不能为空：" + group.Edition);
            }

            foreach (var key in group.Keys)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    throw new InvalidDataException(fileLabel + ": 密钥不能为空：" + group.Edition);
                }
            }
        }

        return manifest;
    }
}

/// <summary>固件许可证密钥版本映射查询（内存字典）。</summary>
public sealed class LicenseEditionKeyStore
{
    private readonly Dictionary<string, WindowsEditionKind> _editions;

    private LicenseEditionKeyStore(Dictionary<string, WindowsEditionKind> editions)
    {
        _editions = editions;
    }

    /// <summary>空映射（不识别任何密钥）。</summary>
    public static LicenseEditionKeyStore Empty { get; }
        = new(new Dictionary<string, WindowsEditionKind>(StringComparer.Ordinal));

    /// <summary>尝试加载清单；失败时返回空映射（不阻断版本选择页）。</summary>
    /// <param name="path">清单路径。</param>
    /// <returns>映射存储。</returns>
    public static LicenseEditionKeyStore TryLoad(string path)
    {
        try
        {
            return FromManifest(LicenseEditionKeyLoader.Load(path));
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or YamlException)
        {
            return Empty;
        }
    }

    /// <summary>由已校验清单构建映射。</summary>
    /// <param name="manifest">密钥版本清单。</param>
    /// <returns>映射存储。</returns>
    public static LicenseEditionKeyStore FromManifest(LicenseEditionKeyManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var map = new Dictionary<string, WindowsEditionKind>(StringComparer.Ordinal);
        foreach (var group in manifest.Keys)
        {
            if (!Enum.TryParse<WindowsEditionKind>(group.Edition?.Trim(), ignoreCase: true, out var edition))
            {
                continue;
            }

            foreach (var key in group.Keys)
            {
                var normalized = NormalizeKey(key);
                if (normalized.Length > 0)
                {
                    map.TryAdd(normalized, edition);
                }
            }
        }

        return new LicenseEditionKeyStore(map);
    }

    /// <summary>按清单识别产品密钥对应版本。</summary>
    /// <param name="productKey">产品密钥。</param>
    /// <param name="edition">识别到的版本类别。</param>
    /// <returns>命中时返回 true。</returns>
    public bool TryResolve(string? productKey, out WindowsEditionKind edition)
    {
        edition = WindowsEditionKind.Unknown;
        var normalized = NormalizeKey(productKey);
        return normalized.Length > 0 && _editions.TryGetValue(normalized, out edition);
    }

    /// <summary>规范化产品密钥（去除非字母数字并转大写）。</summary>
    /// <param name="key">产品密钥。</param>
    /// <returns>规范化密钥。</returns>
    public static string NormalizeKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(key.Length);
        foreach (var ch in key)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToUpperInvariant(ch));
            }
        }

        return builder.ToString();
    }
}

/// <summary>本机 SoftwareLicensingProduct 输出解析（按密钥末 5 位匹配版本）。</summary>
public static class LicensingProductParser
{
    /// <summary>输出行前缀。</summary>
    public const string Prefix = "DESKTOPOPS_LIC=";

    /// <summary>从许可产品输出中查找产品密钥对应版本。</summary>
    /// <param name="productKey">固件 MSDM 产品密钥。</param>
    /// <param name="output">PowerShell 标准输出。</param>
    /// <returns>匹配到的版本类别；未匹配返回 Unknown。</returns>
    public static WindowsEditionKind FindEditionForProductKey(string? productKey, string? output)
    {
        var normalizedKey = LicenseEditionKeyStore.NormalizeKey(productKey);
        if (normalizedKey.Length < 5 || string.IsNullOrWhiteSpace(output))
        {
            return WindowsEditionKind.Unknown;
        }

        var last5 = normalizedKey[^5..];
        var licensedEdition = WindowsEditionKind.Unknown;
        var anyEdition = WindowsEditionKind.Unknown;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            var prefixIndex = line.IndexOf(Prefix, StringComparison.Ordinal);
            if (prefixIndex < 0)
            {
                continue;
            }

            var payload = line[(prefixIndex + Prefix.Length)..];
            var parts = payload.Split('|', 4);
            if (parts.Length < 3)
            {
                continue;
            }

            if (!string.Equals(parts[0].Trim(), last5, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var status = parts[1].Trim();
            var name = parts[2];
            var description = parts.Length > 3 ? parts[3] : string.Empty;
            var edition = WindowsEditionClassifier.Classify(name, editionId: null, description);
            if (edition == WindowsEditionKind.Unknown)
            {
                continue;
            }

            if (status == "1")
            {
                licensedEdition = edition;
                break;
            }

            if (anyEdition == WindowsEditionKind.Unknown)
            {
                anyEdition = edition;
            }
        }

        return licensedEdition != WindowsEditionKind.Unknown ? licensedEdition : anyEdition;
    }
}

/// <summary>固件许可证探测结果。</summary>
/// <param name="ProbeSucceeded">固件表读取是否成功。</param>
/// <param name="HasSlic">是否存在 SLIC 表。</param>
/// <param name="SlicOemId">SLIC 表头 OEM ID。</param>
/// <param name="HasMsdm">是否存在 MSDM 表。</param>
/// <param name="LicenseKeyDetected">是否解析到 MSDM 产品密钥。</param>
/// <param name="ProductKeyLast5">产品密钥末 5 位。</param>
/// <param name="LicenseKeyEdition">密钥对应版本（无法识别为 Unknown）。</param>
public sealed record FirmwareLicenseProbeResult(
    bool ProbeSucceeded,
    bool HasSlic,
    string? SlicOemId,
    bool HasMsdm,
    bool LicenseKeyDetected,
    string? ProductKeyLast5,
    WindowsEditionKind LicenseKeyEdition)
{
    /// <summary>探测失败。</summary>
    public static FirmwareLicenseProbeResult Failed { get; }
        = new(false, false, null, false, false, null, WindowsEditionKind.Unknown);
}

/// <summary>只读探测本机固件 SLIC/MSDM 并解析数字许可证密钥对应版本。</summary>
public sealed class FirmwareLicenseProbe
{
    private static readonly TimeSpan LicensingTimeout = TimeSpan.FromSeconds(30);

    private readonly IAcpiFirmwareTableSource _tables;
    private readonly IProcessRunner _runner;
    private readonly LicenseEditionKeyStore _genericKeys;

    /// <summary>创建固件许可证探测器。</summary>
    /// <param name="tables">ACPI 固件表来源。</param>
    /// <param name="runner">进程执行器（查询 SoftwareLicensingProduct）。</param>
    /// <param name="genericKeys">通用密钥版本映射（可选）。</param>
    public FirmwareLicenseProbe(
        IAcpiFirmwareTableSource tables,
        IProcessRunner runner,
        LicenseEditionKeyStore? genericKeys = null)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(runner);
        _tables = tables;
        _runner = runner;
        _genericKeys = genericKeys ?? LicenseEditionKeyStore.Empty;
    }

    /// <summary>SoftwareLicensingProduct 只读查询脚本（输出密钥末 5 位、许可状态、名称与描述）。</summary>
    public static string LicensingScript { get; } = string.Join(
        Environment.NewLine,
        [
            "$ErrorActionPreference = 'SilentlyContinue'",
            "Get-CimInstance -ClassName SoftwareLicensingProduct -Filter \"PartialProductKey IS NOT NULL\" | ForEach-Object {",
            "  Write-Output ('" + LicensingProductParser.Prefix + "' + [string]$_.PartialProductKey + '|' + [string]$_.LicenseStatus + '|' + [string]$_.Name + '|' + [string]$_.Description)",
            "}"
        ]);

    /// <summary>执行只读探测；任何失败均降级为无密钥结果。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果。</returns>
    public async Task<FirmwareLicenseProbeResult> TryGetAsync(CancellationToken cancellationToken = default)
    {
        AcpiFirmwareTables tables;
        try
        {
            tables = _tables.Read();
        }
        catch (Exception exception) when (
            exception is Win32Exception
                or PlatformNotSupportedException
                or UnauthorizedAccessException)
        {
            return FirmwareLicenseProbeResult.Failed;
        }

        if (!tables.ProbeSucceeded)
        {
            return FirmwareLicenseProbeResult.Failed;
        }

        var productKey = tables.MsdmProductKey?.Trim();
        if (string.IsNullOrEmpty(productKey))
        {
            return new FirmwareLicenseProbeResult(
                true,
                tables.HasSlic,
                tables.SlicOemId,
                tables.HasMsdm,
                LicenseKeyDetected: false,
                ProductKeyLast5: null,
                LicenseKeyEdition: WindowsEditionKind.Unknown);
        }

        var normalized = LicenseEditionKeyStore.NormalizeKey(productKey);
        var last5 = normalized.Length >= 5 ? normalized[^5..] : normalized;
        var edition = await ResolveEditionAsync(productKey, cancellationToken).ConfigureAwait(false);
        return new FirmwareLicenseProbeResult(
            true,
            tables.HasSlic,
            tables.SlicOemId,
            tables.HasMsdm,
            LicenseKeyDetected: true,
            last5,
            edition);
    }

    private async Task<WindowsEditionKind> ResolveEditionAsync(string productKey, CancellationToken cancellationToken)
    {
        if (_genericKeys.TryResolve(productKey, out var manifestEdition))
        {
            return manifestEdition;
        }

        ProcessResult result;
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(LicensingScript));
            result = await _runner.RunAsync(new ProcessRequest
            {
                FileName = "powershell.exe",
                Arguments =
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded
                ],
                Timeout = LicensingTimeout
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception)
        {
            return WindowsEditionKind.Unknown;
        }

        return result.Succeeded
            ? LicensingProductParser.FindEditionForProductKey(productKey, result.StandardOutput)
            : WindowsEditionKind.Unknown;
    }
}

/// <summary>组合硬件平台与固件许可证探测，生成系统版本推荐所需的主机快照。</summary>
public sealed class HostEditionProbe : IHostEditionProbe
{
    private readonly ServerHardwareProbe _hardware;
    private readonly FirmwareLicenseProbe _firmware;
    private readonly OemSystemBuilderManifest? _builders;

    /// <summary>创建主机探测组合器。</summary>
    /// <param name="hardware">硬件平台探测器。</param>
    /// <param name="firmware">固件许可证探测器。</param>
    /// <param name="builders">OEM 整机厂商清单（可为 null）。</param>
    public HostEditionProbe(
        ServerHardwareProbe hardware,
        FirmwareLicenseProbe firmware,
        OemSystemBuilderManifest? builders)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(firmware);
        _hardware = hardware;
        _firmware = firmware;
        _builders = builders;
    }

    /// <inheritdoc />
    public async Task<HostEditionSnapshot> TryGetAsync(CancellationToken cancellationToken = default)
    {
        HardwarePlatformInfo? platform = null;
        try
        {
            platform = await _hardware.TryGetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
        }

        FirmwareLicenseProbeResult license;
        try
        {
            license = await _firmware.TryGetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            license = FirmwareLicenseProbeResult.Failed;
        }

        var assessment = OemBoardClassifier.Classify(platform, license.HasSlic, license.HasMsdm, _builders);
        return new HostEditionSnapshot(
            HardwareProbeSucceeded: platform is not null,
            FirmwareProbeSucceeded: license.ProbeSucceeded,
            IsVirtualMachine: platform?.IsVirtualMachine == true,
            SystemManufacturer: platform?.SystemManufacturer ?? string.Empty,
            SystemProduct: platform?.SystemProduct ?? string.Empty,
            BoardManufacturer: platform?.BoardManufacturer ?? string.Empty,
            BoardProduct: platform?.BoardProduct ?? string.Empty,
            IsOemBoard: assessment.IsOem,
            OemEvidence: assessment.Evidence,
            HasSlic: license.HasSlic,
            HasMsdm: license.HasMsdm,
            LicenseKeyDetected: license.LicenseKeyDetected,
            ProductKeyLast5: license.ProductKeyLast5,
            LicenseKeyEdition: license.LicenseKeyEdition);
    }
}
