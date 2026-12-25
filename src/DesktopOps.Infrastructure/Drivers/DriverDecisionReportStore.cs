using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>driver-decision-report.json v2 读写（读取兼容 v1 裸数组）。</summary>
public static class DriverDecisionReportStore
{
    public const string FileName = "driver-decision-report.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static async Task SaveAsync(
        string directory,
        DriverDecisionReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(report);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        var json = JsonSerializer.Serialize(report, JsonOptions);
        var temp = path + ".new";
        await File.WriteAllTextAsync(temp, json, System.Text.Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    public static DriverDecisionReport? Load(string directory)
    {
        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return doc.RootElement.Deserialize<DriverDecisionReport>(JsonOptions);
            }

            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var v1 = doc.RootElement.Deserialize<List<DriverSelectionDecision>>(JsonOptions) ?? [];
                return new DriverDecisionReport(
                    DriverDecisionReport.CurrentSchemaVersion,
                    DateTimeOffset.UtcNow,
                    false,
                    true,
                    false,
                    v1.Select(item => new DriverDecisionItem(
                        item.InfName,
                        item.HardwareId,
                        item.InfName,
                        string.Empty,
                        null,
                        item.Version,
                        item.SelectedSource.ToString(),
                        null,
                        null,
                        null,
                        null,
                        item.SelectedSource == DriverPackageSource.Backup ? DriverDecisionAction.UseBackup : DriverDecisionAction.UseDownloaded,
                        null,
                        null,
                        item.SelectedSource == DriverPackageSource.Backup ? "Offline" : "Offline",
                        item.Reason)).ToList(),
                    null);
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }
}
