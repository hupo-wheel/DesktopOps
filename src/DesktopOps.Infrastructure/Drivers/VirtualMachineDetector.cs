using System.Text;
using System.Text.Json;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>虚拟机环境探测：只读 CIM 查询 + 清单特征匹配。</summary>
public sealed class VirtualMachineDetector
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(45);

    private readonly IProcessRunner _runner;
    private readonly IReadOnlyList<VirtualMachinePattern> _patterns;

    /// <summary>创建虚拟机探测器。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="manifestDirectory">manifests/drivers 目录。</param>
    public VirtualMachineDetector(IProcessRunner runner, string manifestDirectory)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _patterns = DriverManifestLoader.LoadVirtualMachinePatterns(manifestDirectory);
    }

    /// <summary>执行虚拟机探测。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果；探测失败时按物理机处理以避免误跳过驱动流程。</returns>
    public async Task<VirtualMachineInfo> DetectAsync(CancellationToken cancellationToken = default)
    {
        const string script = """
$cs = Get-CimInstance Win32_ComputerSystem
$bios = Get-CimInstance Win32_BIOS
[pscustomobject]@{
  manufacturer = [string]$cs.Manufacturer
  model = [string]$cs.Model
  biosVendor = [string]$bios.Manufacturer
  biosVersion = [string]$bios.SMBIOSBIOSVersion
  hypervisorPresent = [bool]$cs.HypervisorPresent
} | ConvertTo-Json -Compress -Depth 3
""";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var result = await _runner.RunAsync(
            new ProcessRequest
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
                Timeout = ProbeTimeout
            },
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return VirtualMachineInfo.Physical("虚拟机探测失败，按物理机处理");
        }

        return Parse(result.StandardOutput, _patterns);
    }

    /// <summary>解析探测 JSON 并应用规则。</summary>
    /// <param name="json">CIM 输出 JSON。</param>
    /// <param name="patterns">识别规则。</param>
    /// <returns>识别结果。</returns>
    public static VirtualMachineInfo Parse(
        string json,
        IReadOnlyList<VirtualMachinePattern> patterns)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return VirtualMachineInfo.Physical("虚拟机探测输出为空");
        }

        var start = json.IndexOf('{', StringComparison.Ordinal);
        var end = json.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return VirtualMachineInfo.Physical("虚拟机探测输出中未找到 JSON");
        }

        try
        {
            using var document = JsonDocument.Parse(json[start..(end + 1)]);
            var root = document.RootElement;
            var facts = new VirtualizationFacts(
                GetString(root, "manufacturer"),
                GetString(root, "model"),
                GetString(root, "biosVendor"),
                GetString(root, "biosVersion"),
                GetBool(root, "hypervisorPresent"));
            return VirtualMachineIdentifier.Identify(facts, patterns);
        }
        catch (JsonException)
        {
            return VirtualMachineInfo.Physical("虚拟机探测 JSON 解析失败");
        }
    }

    private static string GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool GetBool(JsonElement root, string name)
        => root.TryGetProperty(name, out var value)
            && (value.ValueKind == JsonValueKind.True
                || (value.ValueKind == JsonValueKind.String
                    && bool.TryParse(value.GetString(), out var parsed) && parsed));
}
