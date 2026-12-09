using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>P4-B 报告模型（JSON 结构）。</summary>
public sealed class P4BReportModel
{
    /// <summary>生成时间。</summary>
    public string GeneratedAtUtc { get; set; } = string.Empty;

    /// <summary>运行名称。</summary>
    public string RunName { get; set; } = string.Empty;

    /// <summary>配置标识。</summary>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>目标主机。</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>是否演练。</summary>
    public bool DryRun { get; set; }

    /// <summary>汇总。</summary>
    public P4BReportSummary Summary { get; set; } = new();

    /// <summary>调用明细。</summary>
    public List<P4BReportStep> Steps { get; set; } = [];

    /// <summary>操作前后差异。</summary>
    public List<P4BReportDiff> Diff { get; set; } = [];

    /// <summary>日志汇总（来自步骤日志）。</summary>
    public P4BReportJournalSummary Journal { get; set; } = new();
}

/// <summary>报告汇总。</summary>
public sealed class P4BReportSummary
{
    /// <summary>调用次数。</summary>
    public int Calls { get; set; }

    /// <summary>成功调用次数。</summary>
    public int SucceededCalls { get; set; }

    /// <summary>失败调用次数。</summary>
    public int FailedCalls { get; set; }

    /// <summary>变更总数。</summary>
    public int Changes { get; set; }

    /// <summary>跳过项总数。</summary>
    public int SkippedItems { get; set; }

    /// <summary>未通过回读验证的步骤。</summary>
    public int UnverifiedSteps { get; set; }

    /// <summary>需要重启的步骤。</summary>
    public int RebootSteps { get; set; }
}

/// <summary>单个调用的报告行。</summary>
public sealed class P4BReportStep
{
    /// <summary>步骤/探针名。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>是否成功。</summary>
    public bool Succeeded { get; set; }

    /// <summary>退出码。</summary>
    public int ExitCode { get; set; }

    /// <summary>耗时毫秒。</summary>
    public double DurationMs { get; set; }

    /// <summary>是否演练。</summary>
    public bool DryRun { get; set; }

    /// <summary>变更数。</summary>
    public int Changes { get; set; }

    /// <summary>跳过数。</summary>
    public int Skipped { get; set; }

    /// <summary>回读验证。</summary>
    public bool Verified { get; set; }

    /// <summary>存在待变更。</summary>
    public bool WouldChange { get; set; }

    /// <summary>需要重启。</summary>
    public bool RebootRequired { get; set; }

    /// <summary>失败说明。</summary>
    public string? Message { get; set; }

    /// <summary>变更明细。</summary>
    public JsonArray? ChangeDetails { get; set; }
}

/// <summary>前后差异行。</summary>
public sealed class P4BReportDiff
{
    /// <summary>区域。</summary>
    public string Area { get; set; } = string.Empty;

    /// <summary>条目。</summary>
    public string Item { get; set; } = string.Empty;

    /// <summary>之前。</summary>
    public string? Before { get; set; }

    /// <summary>之后。</summary>
    public string? After { get; set; }
}

/// <summary>步骤日志汇总。</summary>
public sealed class P4BReportJournalSummary
{
    /// <summary>成功步骤数。</summary>
    public int Succeeded { get; set; }

    /// <summary>失败步骤数。</summary>
    public int Failed { get; set; }

    /// <summary>跳过步骤数。</summary>
    public int Skipped { get; set; }

    /// <summary>取消步骤数。</summary>
    public int Cancelled { get; set; }
}

/// <summary>由证据目录合成 JSON + HTML 报告。</summary>
public static class P4BReportBuilder
{
    private static readonly JsonSerializerOptions CallOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions ReportOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>构建报告。</summary>
    /// <param name="evidenceDirectory">证据目录（含 calls/）。</param>
    /// <param name="runName">运行名称。</param>
    /// <param name="profileId">配置标识。</param>
    /// <param name="target">目标主机。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <param name="journalPath">步骤日志路径（可空）。</param>
    /// <returns>报告路径与模型。</returns>
    public static (string JsonPath, string HtmlPath, P4BReportModel Model) Build(
        string evidenceDirectory,
        string runName,
        string profileId,
        string target,
        bool dryRun,
        string? journalPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(evidenceDirectory);
        var root = Path.GetFullPath(evidenceDirectory);
        var callsDirectory = Path.Combine(root, "calls");
        var calls = LoadCalls(callsDirectory);

        var model = new P4BReportModel
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            RunName = runName,
            ProfileId = profileId,
            Target = target,
            DryRun = dryRun
        };

        JsonObject? preSnapshot = null;
        JsonObject? postSnapshot = null;
        foreach (var call in calls)
        {
            var row = new P4BReportStep
            {
                Name = call.Name ?? string.Empty,
                Succeeded = call.Succeeded,
                ExitCode = call.ExitCode,
                DurationMs = Math.Round(call.DurationMs, 1),
                Message = call.Message
            };

            var payload = TryParse(call.Json);
            if (payload is not null)
            {
                row.DryRun = payload["dryRun"]?.GetValue<bool>() ?? false;
                row.Verified = payload["verified"]?.GetValue<bool>() ?? false;
                row.WouldChange = payload["wouldChange"]?.GetValue<bool>() ?? false;
                row.RebootRequired = payload["rebootRequired"]?.GetValue<bool>() ?? false;
                row.ChangeDetails = payload["changes"] as JsonArray;
                row.Changes = row.ChangeDetails?.Count ?? 0;
                row.Skipped = (payload["skipped"] as JsonArray)?.Count ?? 0;
            }

            model.Summary.Calls++;
            if (call.Succeeded)
            {
                model.Summary.SucceededCalls++;
            }
            else
            {
                model.Summary.FailedCalls++;
            }

            model.Summary.Changes += row.Changes;
            model.Summary.SkippedItems += row.Skipped;
            if (call.Succeeded && !row.Verified && payload is not null)
            {
                model.Summary.UnverifiedSteps++;
            }

            if (row.RebootRequired)
            {
                model.Summary.RebootSteps++;
            }

            model.Steps.Add(row);

            if (payload?["details"]?["snapshot"] is JsonObject snapshot)
            {
                if (string.Equals(call.Name, "B00-audit-pre", StringComparison.Ordinal))
                {
                    preSnapshot = snapshot;
                }
                else if (string.Equals(call.Name, "B91-audit-post", StringComparison.Ordinal))
                {
                    postSnapshot = snapshot;
                }
            }
        }

        if (preSnapshot is not null && postSnapshot is not null)
        {
            model.Diff = DiffSnapshots(preSnapshot, postSnapshot);
        }

        if (!string.IsNullOrWhiteSpace(journalPath) && File.Exists(journalPath))
        {
            model.Journal = SummarizeJournal(journalPath);
        }

        var jsonPath = Path.Combine(root, "report.json");
        var htmlPath = Path.Combine(root, "report.html");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(model, ReportOptions), Utf8NoBom);
        File.WriteAllText(htmlPath, RenderHtml(model), Utf8NoBom);
        return (jsonPath, htmlPath, model);
    }

    private static List<P4BCallRecord> LoadCalls(string callsDirectory)
    {
        var calls = new List<P4BCallRecord>();
        if (!Directory.Exists(callsDirectory))
        {
            return calls;
        }

        foreach (var file in Directory.GetFiles(callsDirectory, "*.json").OrderBy(static path => path, StringComparer.Ordinal))
        {
            try
            {
                var record = JsonSerializer.Deserialize<P4BCallRecord>(
                    File.ReadAllText(file),
                    CallOptions);
                if (record is not null)
                {
                    calls.Add(record);
                }
            }
            catch (JsonException)
            {
            }
        }

        return calls;
    }

    private static JsonObject? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null")
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<P4BReportDiff> DiffSnapshots(JsonObject before, JsonObject after)
    {
        var diffs = new List<P4BReportDiff>();
        CompareScalar(before, after, "系统", "locale.systemLocale", diffs);
        CompareScalar(before, after, "系统", "locale.uiOverride", diffs);
        CompareScalar(before, after, "系统", "locale.homeLocation", diffs);
        CompareScalar(before, after, "系统", "locale.timezone", diffs);
        CompareScalar(before, after, "电源", "power.scheme", diffs);
        CompareScalar(before, after, "外壳", "shell.machineLayoutExists", diffs);
        CompareScalar(before, after, "外壳", "shell.machineLayoutSha256", diffs);
        CompareScalar(before, after, "外壳", "shell.hkcuLayout.data", diffs);
        CompareScalar(before, after, "驱动", "drivers.count", diffs);
        CompareScalar(before, after, "软件", "software.uninstallEntries", diffs);
        CompareArray(before, after, "服务", "services", "name", "start", diffs);
        CompareArray(before, after, "功能", "features", "name", "state", diffs);
        CompareArray(before, after, "注册表", "registryValues", "id", "value", diffs);
        return diffs;
    }

    private static void CompareScalar(
        JsonObject before,
        JsonObject after,
        string area,
        string path,
        List<P4BReportDiff> diffs)
    {
        var beforeValue = Resolve(before, path);
        var afterValue = Resolve(after, path);
        if (!string.Equals(beforeValue, afterValue, StringComparison.Ordinal))
        {
            diffs.Add(new P4BReportDiff { Area = area, Item = path, Before = beforeValue, After = afterValue });
        }
    }

    private static void CompareArray(
        JsonObject before,
        JsonObject after,
        string area,
        string arrayName,
        string keyName,
        string valueName,
        List<P4BReportDiff> diffs)
    {
        var beforeMap = ToMap(before[arrayName] as JsonArray, keyName, valueName);
        var afterMap = ToMap(after[arrayName] as JsonArray, keyName, valueName);
        foreach (var key in beforeMap.Keys.Union(afterMap.Keys, StringComparer.Ordinal).OrderBy(static key => key, StringComparer.Ordinal))
        {
            beforeMap.TryGetValue(key, out var beforeValue);
            afterMap.TryGetValue(key, out var afterValue);
            if (!string.Equals(beforeValue, afterValue, StringComparison.Ordinal))
            {
                diffs.Add(new P4BReportDiff
                {
                    Area = area,
                    Item = key,
                    Before = beforeValue,
                    After = afterValue
                });
            }
        }
    }

    private static Dictionary<string, string?> ToMap(JsonArray? array, string keyName, string valueName)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (array is null)
        {
            return map;
        }

        foreach (var node in array)
        {
            if (node is not JsonObject item)
            {
                continue;
            }

            var key = item[keyName]?.ToString();
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            map[key] = item[valueName]?.ToString();
        }

        return map;
    }

    private static string? Resolve(JsonObject root, string path)
    {
        JsonNode? current = root;
        foreach (var segment in path.Split('.'))
        {
            if (current is not JsonObject obj)
            {
                return null;
            }

            current = obj[segment];
        }

        return current?.ToString();
    }

    private static P4BReportJournalSummary SummarizeJournal(string journalPath)
    {
        var summary = new P4BReportJournalSummary();
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(journalPath));
            if (document.RootElement.TryGetProperty("steps", out var steps)
                && steps.ValueKind == JsonValueKind.Object)
            {
                foreach (var step in steps.EnumerateObject())
                {
                    var status = step.Value.TryGetProperty("status", out var statusElement)
                        ? statusElement.GetString()
                        : null;
                    switch (status)
                    {
                        case "Succeeded":
                            summary.Succeeded++;
                            break;
                        case "Failed":
                            summary.Failed++;
                            break;
                        case "Skipped":
                            summary.Skipped++;
                            break;
                        case "Cancelled":
                            summary.Cancelled++;
                            break;
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return summary;
    }

    private static string RenderHtml(P4BReportModel model)
    {
        var builder = new StringBuilder();
        builder.AppendLine("<!DOCTYPE html>");
        builder.AppendLine("<html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        builder.AppendLine("<title>DesktopOps P4-B 报告</title>");
        builder.AppendLine("<style>");
        builder.AppendLine("body{font-family:'Segoe UI',sans-serif;margin:24px;color:#1f2328;background:#fafbfc}");
        builder.AppendLine("h1{font-size:22px}h2{font-size:17px;margin-top:28px;border-bottom:1px solid #d0d7de;padding-bottom:6px}");
        builder.AppendLine("table{border-collapse:collapse;width:100%;font-size:13px;margin-top:8px}");
        builder.AppendLine("th,td{border:1px solid #d0d7de;padding:6px 8px;text-align:left;vertical-align:top}");
        builder.AppendLine("th{background:#f0f3f6}");
        builder.AppendLine(".ok{color:#1a7f37;font-weight:600}.bad{color:#cf222e;font-weight:600}.warn{color:#9a6700;font-weight:600}");
        builder.AppendLine(".meta{color:#57606a;font-size:13px}");
        builder.AppendLine("</style></head><body>");
        builder.AppendLine("<h1>DesktopOps P4-B 配置报告</h1>");
        builder.AppendLine("<p class=\"meta\">生成时间（UTC）：" + E(model.GeneratedAtUtc)
            + " ｜ 运行：" + E(model.RunName)
            + " ｜ 配置：" + E(model.ProfileId)
            + " ｜ 目标：" + E(model.Target)
            + " ｜ 模式：" + (model.DryRun ? "dry-run（未写入）" : "真实执行") + "</p>");

        builder.AppendLine("<h2>汇总</h2>");
        builder.AppendLine("<table><tr><th>调用</th><th>成功</th><th>失败</th><th>变更项</th><th>跳过项</th><th>回读未通过</th><th>需重启</th></tr>");
        builder.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"<tr><td>{model.Summary.Calls}</td><td>{model.Summary.SucceededCalls}</td><td>{model.Summary.FailedCalls}</td><td>{model.Summary.Changes}</td><td>{model.Summary.SkippedItems}</td><td>{model.Summary.UnverifiedSteps}</td><td>{model.Summary.RebootSteps}</td></tr>"));
        builder.AppendLine("</table>");

        builder.AppendLine("<h2>步骤日志</h2>");
        builder.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"<p class=\"meta\">成功 {model.Journal.Succeeded} ｜ 失败 {model.Journal.Failed} ｜ 跳过 {model.Journal.Skipped} ｜ 取消 {model.Journal.Cancelled}</p>"));

        builder.AppendLine("<h2>调用明细</h2>");
        builder.AppendLine("<table><tr><th>#</th><th>步骤/探针</th><th>结果</th><th>变更</th><th>跳过</th><th>回读</th><th>耗时(ms)</th><th>变更明细</th></tr>");
        var index = 0;
        foreach (var step in model.Steps)
        {
            index++;
            var status = step.Succeeded
                ? "<span class=\"ok\">成功</span>"
                : "<span class=\"bad\">失败</span>";
            var verified = step.Verified ? "<span class=\"ok\">通过</span>" : "<span class=\"warn\">未通过</span>";
            var details = new StringBuilder();
            if (step.ChangeDetails is { } changes)
            {
                foreach (var change in changes)
                {
                    details.Append(E(change?["target"]?.ToString())).Append('：')
                        .Append(E(change?["current"]?.ToString())).Append(" → ")
                        .Append(E(change?["desired"]?.ToString())).Append('（')
                        .Append(E(change?["action"]?.ToString())).Append("）<br>");
                }
            }

            if (!string.IsNullOrWhiteSpace(step.Message))
            {
                details.Append("<span class=\"bad\">").Append(E(step.Message)).Append("</span>");
            }

            builder.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"<tr><td>{index}</td><td>{E(step.Name)}</td><td>{status}</td><td>{step.Changes}</td><td>{step.Skipped}</td><td>{verified}</td><td>{step.DurationMs}</td><td>{details}</td></tr>"));
        }

        builder.AppendLine("</table>");

        builder.AppendLine("<h2>前后差异（B00 → B91）</h2>");
        if (model.Diff.Count == 0)
        {
            builder.AppendLine("<p class=\"meta\">无差异或快照缺失。</p>");
        }
        else
        {
            builder.AppendLine("<table><tr><th>区域</th><th>条目</th><th>之前</th><th>之后</th></tr>");
            foreach (var diff in model.Diff)
            {
                builder.AppendLine("<tr><td>" + E(diff.Area) + "</td><td>" + E(diff.Item) + "</td><td>"
                    + E(diff.Before) + "</td><td>" + E(diff.After) + "</td></tr>");
            }

            builder.AppendLine("</table>");
        }

        builder.AppendLine("<h2>回滚</h2>");
        builder.AppendLine("<p class=\"meta\">回滚入口：DesktopOps.Cli remote rollback --target &lt;host&gt; --allow-mutations"
            + "（基于目标机 C:\\ProgramData\\DesktopOps\\state\\p4b\\backup 的 B01 备份）。"
            + "软件/驱动卸载仅在清单提供规格时尽力而为；红线步骤回滚同样需要 --approve。</p>");
        builder.AppendLine("</body></html>");
        return builder.ToString();
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
