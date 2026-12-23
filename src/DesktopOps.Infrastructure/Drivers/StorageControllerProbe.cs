using System.Text;
using System.Text.Json;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>存储控制器（Intel VMD / AMD RAID / AHCI / NVMe）只读探测器。</summary>
public sealed class StorageControllerProbe
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(1);

    private readonly IProcessRunner _runner;
    private readonly IReadOnlyList<StorageControllerRule> _rules;

    /// <summary>创建存储控制器探测器。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="manifestDirectory">manifests/drivers 目录。</param>
    public StorageControllerProbe(IProcessRunner runner, string manifestDirectory)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _rules = DriverManifestLoader.LoadStorageControllerRules(manifestDirectory);
    }

    /// <summary>探测并分类存储控制器。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类结果；探测失败时返回 Unknown。</returns>
    public async Task<StorageControllerInfo> DetectAsync(CancellationToken cancellationToken = default)
    {
        var controllers = await ProbeControllersAsync(cancellationToken).ConfigureAwait(false);
        return StorageControllerClassifier.Classify(controllers, _rules);
    }

    /// <summary>只读枚举存储控制器证据。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>控制器列表；失败时为空。</returns>
    public async Task<IReadOnlyList<StorageControllerEvidence>> ProbeControllersAsync(
        CancellationToken cancellationToken = default)
    {
        const string script = """
$items = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.Class -in @('SCSIAdapter','HDC','System') } | ForEach-Object {
  $service = ''
  try {
    $prop = Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName 'DEVPKEY_Device_Service' -ErrorAction Stop
    if ($null -ne $prop.Data) { $service = [string]$prop.Data }
  } catch { }
  [pscustomobject]@{
    instanceId = [string]$_.InstanceId
    friendlyName = [string]$_.FriendlyName
    className = [string]$_.Class
    serviceName = $service
  }
})
$items | ConvertTo-Json -Compress -Depth 4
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
            return [];
        }

        return Parse(result.StandardOutput);
    }

    /// <summary>解析控制器 JSON。</summary>
    /// <param name="json">PowerShell 输出。</param>
    /// <returns>控制器证据列表。</returns>
    public static IReadOnlyList<StorageControllerEvidence> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var start = json.IndexOfAny(['{', '[']);
        if (start < 0)
        {
            return [];
        }

        var jsonText = json[start..].Trim();
        var closing = jsonText.StartsWith('[') ? jsonText.LastIndexOf(']') : jsonText.LastIndexOf('}');
        if (closing <= 0)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(jsonText[..(closing + 1)]);
            var root = document.RootElement;
            var result = new List<StorageControllerEvidence>();
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    AddItem(result, item);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                AddItem(result, root);
            }

            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void AddItem(List<StorageControllerEvidence> result, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var instanceId = GetString(item, "instanceId");
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return;
        }

        result.Add(new StorageControllerEvidence(
            instanceId,
            GetString(item, "friendlyName"),
            GetString(item, "className"),
            GetString(item, "serviceName")));
    }

    private static string GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
