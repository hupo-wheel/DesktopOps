using System.Globalization;
using System.Text.Json;

namespace DesktopOps.Integration.Tests;

/// <summary>VM 集成测试设置；由 tests/TestSettings.local.json 与 DESKTOPOPS_* 环境变量提供。</summary>
public sealed record VmTestSettings(bool Enabled, string Host, int Port, string CredentialName)
{
    /// <summary>加载设置：本地 JSON 为基底，环境变量优先覆盖。</summary>
    /// <returns>设置快照。</returns>
    public static VmTestSettings Load()
    {
        var enabled = false;
        var host = string.Empty;
        var port = 5985;
        var credential = "vm";

        var localPath = Path.Combine(FindRepositoryRoot(), "tests", "TestSettings.local.json");
        if (File.Exists(localPath))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(localPath));
                if (document.RootElement.TryGetProperty("TestSettings", out var section))
                {
                    enabled = ReadBool(section, "VmEnabled") ?? enabled;
                    host = ReadString(section, "VmHost") ?? host;
                    port = ReadInt(section, "VmPort") ?? port;
                    credential = ReadString(section, "CredentialName") ?? credential;
                }
            }
            catch (JsonException)
            {
            }
            catch (IOException)
            {
            }
        }

        enabled = ReadEnvBool("DESKTOPOPS_TESTSETTINGS__VMENABLED") ?? enabled;
        if (Environment.GetEnvironmentVariable("DESKTOPOPS_VM_HOST") is { Length: > 0 } envHost)
        {
            host = envHost;
        }

        if (int.TryParse(
            Environment.GetEnvironmentVariable("DESKTOPOPS_VM_PORT"),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var envPort))
        {
            port = envPort;
        }

        if (Environment.GetEnvironmentVariable("DESKTOPOPS_VM_CREDENTIAL") is { Length: > 0 } envCredential)
        {
            credential = envCredential;
        }

        return new VmTestSettings(enabled, host.Trim(), port, credential.Trim());
    }

    /// <summary>是否显式请求运行 VM 集成测试（必须设置 DESKTOPOPS_RUN_VM_TESTS=1）。</summary>
    public static bool RunVmTestsRequested
        => string.Equals(
            Environment.GetEnvironmentVariable("DESKTOPOPS_RUN_VM_TESTS")?.Trim(),
            "1",
            StringComparison.Ordinal);

    /// <summary>从测试输出目录向上定位仓库根（包含 DesktopOps.sln）。</summary>
    /// <returns>仓库根目录。</returns>
    public static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DesktopOps.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "未找到仓库根目录（从测试输出目录向上未发现 DesktopOps.sln）。");
    }

    private static string? ReadString(JsonElement section, string name)
        => section.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool? ReadBool(JsonElement section, string name)
        => section.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static int? ReadInt(JsonElement section, string name)
        => section.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : null;

    private static bool? ReadEnvBool(string name)
        => Environment.GetEnvironmentVariable(name)?.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" => true,
            "0" or "false" or "no" => false,
            _ => null
        };
}

/// <summary>仅在启用 TestSettings:VmEnabled 且显式设置 DESKTOPOPS_RUN_VM_TESTS=1 时运行；否则标记跳过。</summary>
public sealed class VmFactAttribute : FactAttribute
{
    /// <summary>创建 VM 事实特性。</summary>
    public VmFactAttribute()
    {
        var settings = VmTestSettings.Load();
        if (!settings.Enabled)
        {
            Skip = "未启用 TestSettings:VmEnabled（tests/TestSettings.local.json 或 DESKTOPOPS_TESTSETTINGS__VMENABLED=true）";
        }
        else if (!VmTestSettings.RunVmTestsRequested)
        {
            Skip = "已配置 VM 但未显式设置 DESKTOPOPS_RUN_VM_TESTS=1；请先确认一次性 VM 已开机并打好快照";
        }
    }
}
