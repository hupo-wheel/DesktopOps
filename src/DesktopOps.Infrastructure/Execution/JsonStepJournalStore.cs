using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DesktopOps.Core.Execution;

namespace DesktopOps.Infrastructure.Execution;

/// <summary>以 JSON 文件持久化步骤日志，用于断点续跑。</summary>
public sealed partial class JsonStepJournalStore : IStepJournalStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _directory;
    private readonly string? _fileName;

    /// <summary>创建存储。</summary>
    /// <param name="directory">日志目录。</param>
    /// <param name="fileName">日志文件名（可选；默认 &lt;planId&gt;.json）。</param>
    public JsonStepJournalStore(string directory, string? fileName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        if (fileName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            if (fileName != Path.GetFileName(fileName)
                || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("日志文件名非法。", nameof(fileName));
            }

            _fileName = fileName;
        }
    }

    /// <summary>日志目录。</summary>
    public string DirectoryPath => _directory;

    /// <summary>解析计划日志文件路径。</summary>
    /// <param name="planId">计划标识。</param>
    /// <returns>文件路径。</returns>
    public string GetJournalPath(string planId)
    {
        ValidatePlanId(planId);
        return Path.Combine(_directory, _fileName ?? planId + ".json");
    }

    /// <inheritdoc />
    public async Task<ExecutionJournal?> LoadAsync(
        string planId,
        CancellationToken cancellationToken = default)
    {
        var path = GetJournalPath(planId);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ExecutionJournal>(text, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task SaveStepAsync(
        string planId,
        StepJournalEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Directory.CreateDirectory(_directory);

        var journal = await LoadAsync(planId, cancellationToken).ConfigureAwait(false)
            ?? ExecutionJournal.Empty(planId);
        var steps = new Dictionary<string, StepJournalEntry>(journal.Steps, StringComparer.Ordinal)
        {
            [entry.StepId] = entry
        };

        var json = JsonSerializer.Serialize(
            new ExecutionJournal(planId, steps),
            SerializerOptions);
        var path = GetJournalPath(planId);
        var temporaryPath = path + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, json, Utf8NoBom, cancellationToken)
            .ConfigureAwait(false);
        File.Move(temporaryPath, path, overwrite: true);
    }

    /// <summary>清除计划日志（用于 --force 重新执行）。</summary>
    /// <param name="planId">计划标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务。</returns>
    public Task ClearAsync(string planId, CancellationToken cancellationToken = default)
    {
        var path = GetJournalPath(planId);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private static void ValidatePlanId(string planId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        if (!PlanIdRegex().IsMatch(planId))
        {
            throw new ArgumentException(
                "计划标识只能包含字母、数字、点、下划线与连字符（1-64 字符）。",
                nameof(planId));
        }
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex PlanIdRegex();
}
