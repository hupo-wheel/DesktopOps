using System.Text;
using System.Text.Json;
using DesktopOps.Core.Images;

namespace DesktopOps.Infrastructure.Images.Routing;

/// <summary>持久化候选源历史吞吐、成功率与冷却状态。</summary>
public sealed class SourceMetricsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly string _path;
    private readonly object _gate = new();

    /// <summary>创建指标存储。</summary>
    /// <param name="path">JSON 文件路径。</param>
    public SourceMetricsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    /// <summary>存储文件路径。</summary>
    public string FilePath => _path;

    /// <summary>加载全部指标。</summary>
    /// <returns>以候选源 Id 为键的指标表。</returns>
    public IReadOnlyDictionary<string, SourceRouteMetrics> Load()
    {
        lock (_gate)
        {
            return LoadUnsafe();
        }
    }

    /// <summary>记录候选源成功并更新指数加权吞吐。</summary>
    /// <param name="candidate">候选源。</param>
    /// <param name="throughputBytesPerSecond">本次平均吞吐（字节/秒）。</param>
    /// <param name="now">当前时间。</param>
    public void RecordSuccess(ImageSourceCandidate candidate, double throughputBytesPerSecond, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_gate)
        {
            var metrics = LoadUnsafe();
            var previous = metrics.TryGetValue(candidate.Id, out var existing) ? existing : null;
            var sample = double.IsFinite(throughputBytesPerSecond) && throughputBytesPerSecond > 0
                ? throughputBytesPerSecond
                : 0;
            var throughput = previous is { ThroughputBytesPerSecond: > 0 } && sample > 0
                ? previous.ThroughputBytesPerSecond * 0.7 + sample * 0.3
                : sample;
            metrics[candidate.Id] = new SourceRouteMetrics(
                candidate.Id,
                candidate.Kind,
                throughput,
                (previous?.SuccessCount ?? 0) + 1,
                previous?.FailureCount ?? 0,
                previous?.LastFailureUtc,
                CooldownUntilUtc: null,
                now);
            Save(metrics);
        }
    }

    /// <summary>记录候选源失败并进入冷却。</summary>
    /// <param name="candidate">候选源。</param>
    /// <param name="cooldown">冷却时长。</param>
    /// <param name="now">当前时间。</param>
    public void RecordFailure(ImageSourceCandidate candidate, TimeSpan cooldown, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_gate)
        {
            var metrics = LoadUnsafe();
            var previous = metrics.TryGetValue(candidate.Id, out var existing) ? existing : null;
            metrics[candidate.Id] = new SourceRouteMetrics(
                candidate.Id,
                candidate.Kind,
                previous?.ThroughputBytesPerSecond ?? 0,
                previous?.SuccessCount ?? 0,
                (previous?.FailureCount ?? 0) + 1,
                now,
                now + cooldown,
                now);
            Save(metrics);
        }
    }

    private Dictionary<string, SourceRouteMetrics> LoadUnsafe()
    {
        if (!File.Exists(_path))
        {
            return new Dictionary<string, SourceRouteMetrics>(StringComparer.Ordinal);
        }

        try
        {
            var json = File.ReadAllText(_path, Utf8NoBom);
            var items = JsonSerializer.Deserialize<Dictionary<string, SourceRouteMetrics>>(json, SerializerOptions);
            return items is null
                ? new Dictionary<string, SourceRouteMetrics>(StringComparer.Ordinal)
                : new Dictionary<string, SourceRouteMetrics>(items, StringComparer.Ordinal);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Dictionary<string, SourceRouteMetrics>(StringComparer.Ordinal);
        }
    }

    private void Save(Dictionary<string, SourceRouteMetrics> metrics)
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(metrics, SerializerOptions);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json, Utf8NoBom);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 指标持久化失败不影响下载。
        }
    }
}
