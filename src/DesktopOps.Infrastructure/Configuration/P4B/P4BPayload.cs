using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOps.Infrastructure.Configuration.P4B;

/// <summary>P4-B 远程步骤返回的结构化结果。</summary>
public sealed class P4BStepOutput
{
    /// <summary>步骤标识。</summary>
    public string? StepId { get; set; }

    /// <summary>是否演练。</summary>
    public bool DryRun { get; set; }

    /// <summary>变更项。</summary>
    public List<P4BChange> Changes { get; set; } = [];

    /// <summary>跳过项。</summary>
    public List<P4BSkippedItem> Skipped { get; set; } = [];

    /// <summary>回读验证是否通过（演练时为 true）。</summary>
    public bool Verified { get; set; } = true;

    /// <summary>是否存在变更。</summary>
    public bool WouldChange { get; set; }

    /// <summary>是否需要重启。</summary>
    public bool RebootRequired { get; set; }

    /// <summary>附加明细（快照、逐包记录等）。</summary>
    public JsonElement? Details { get; set; }
}

/// <summary>单项变更。</summary>
public sealed class P4BChange
{
    /// <summary>目标。</summary>
    public string? Target { get; set; }

    /// <summary>当前值。</summary>
    public string? Current { get; set; }

    /// <summary>目标值。</summary>
    public string? Desired { get; set; }

    /// <summary>动作。</summary>
    public string? Action { get; set; }
}

/// <summary>跳过项。</summary>
public sealed class P4BSkippedItem
{
    /// <summary>目标。</summary>
    public string? Target { get; set; }

    /// <summary>原因。</summary>
    public string? Reason { get; set; }
}

/// <summary>P4-B 负载与结果序列化。</summary>
public static class P4BJson
{
    /// <summary>负载序列化选项（camelCase）。</summary>
    public static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>结果反序列化选项（大小写不敏感）。</summary>
    public static readonly JsonSerializerOptions ResultOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>编码负载为 Base64。</summary>
    /// <param name="payload">匿名负载对象。</param>
    /// <returns>Base64 文本。</returns>
    public static string Encode(object payload)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, PayloadOptions)));

    /// <summary>解析步骤结果。</summary>
    /// <param name="json">远程返回 JSON。</param>
    /// <returns>结果；无法解析时为 null。</returns>
    public static P4BStepOutput? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "null")
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<P4BStepOutput>(json, ResultOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>把结果序列化为缩进 JSON（用于证据与报告）。</summary>
    /// <param name="output">结果。</param>
    /// <returns>JSON 文本。</returns>
    public static string Pretty(P4BStepOutput output)
        => JsonSerializer.Serialize(output, PrettyOptions);
}
