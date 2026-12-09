using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Deployment;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>缓存中的单个文件记录。</summary>
public sealed class WimCacheFile
{
    /// <summary>相对条目目录的路径。</summary>
    public string RelativePath { get; set; } = string.Empty;

    /// <summary>文件 SHA256（小写）。</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>文件大小。</summary>
    public long SizeBytes { get; set; }
}

/// <summary>wimcache 条目元数据。</summary>
public sealed class WimCacheMetadata
{
    /// <summary>元数据版本。</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>缓存键：原始 ISO 的 SHA256（非 WIM 哈希）。</summary>
    public string IsoSha256 { get; set; } = string.Empty;

    /// <summary>ISO 源显示路径。</summary>
    public string IsoPath { get; set; } = string.Empty;

    /// <summary>采用的 install 索引。</summary>
    public int InstallIndex { get; set; }

    /// <summary>SKU（EditionId）。</summary>
    public string Sku { get; set; } = string.Empty;

    /// <summary>servicing 更新/功能清单。</summary>
    public List<string> Servicing { get; set; } = [];

    /// <summary>features 清单。</summary>
    public List<string> Features { get; set; } = [];

    /// <summary>生成时间（UTC）。</summary>
    public DateTimeOffset GeneratedAtUtc { get; set; }

    /// <summary>占用空间。</summary>
    public long SizeBytes { get; set; }

    /// <summary>文件记录。</summary>
    public List<WimCacheFile> Files { get; set; } = [];
}

/// <summary>缓存检查结果。</summary>
/// <param name="CacheKey">缓存键。</param>
/// <param name="EntryDirectory">条目目录。</param>
/// <param name="State">状态。</param>
/// <param name="RequiredBytes">所需空间。</param>
/// <param name="FreeBytes">可用空间（无法探测时为 null）。</param>
/// <param name="Message">说明。</param>
public sealed record ImageCacheInspection(
    string CacheKey,
    string EntryDirectory,
    ImageCacheState State,
    long RequiredBytes,
    long? FreeBytes,
    string Message);

/// <summary>缓存清理结果。</summary>
/// <param name="Deleted">已删除的键。</param>
/// <param name="BlockedReferenced">因被部署计划引用而拒绝删除的键。</param>
/// <param name="Missing">不存在的键。</param>
public sealed record CacheCleanResult(
    IReadOnlyList<string> Deleted,
    IReadOnlyList<string> BlockedReferenced,
    IReadOnlyList<string> Missing);

/// <summary>按 ISO SHA256 组织的 wimcache：命中校验元数据与实际哈希；被引用条目禁止删除。</summary>
public sealed partial class ImageCacheStore
{
    /// <summary>元数据文件名。</summary>
    public const string MetadataFileName = "metadata.json";

    /// <summary>引用登记文件名。</summary>
    public const string ReferencesFileName = "references.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();

    /// <summary>创建缓存存储。</summary>
    /// <param name="rootDirectory">缓存根目录。</param>
    public ImageCacheStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    /// <summary>缓存根目录。</summary>
    public string RootDirectory { get; }

    /// <summary>校验缓存键格式（64 位小写十六进制）。</summary>
    /// <param name="key">缓存键。</param>
    /// <returns>是否合法。</returns>
    public static bool IsValidKey(string? key) => key is not null && KeyRegex().IsMatch(key);

    /// <summary>获取条目目录。</summary>
    /// <param name="key">缓存键。</param>
    /// <returns>条目目录。</returns>
    public string GetEntryDirectory(string key)
    {
        ValidateKey(key);
        return Path.Combine(RootDirectory, key);
    }

    /// <summary>获取元数据文件路径。</summary>
    /// <param name="key">缓存键。</param>
    /// <returns>元数据路径。</returns>
    public string GetMetadataPath(string key) => Path.Combine(GetEntryDirectory(key), MetadataFileName);

    /// <summary>只读检查缓存状态：不创建目录、不写任何文件。</summary>
    /// <param name="key">缓存键（ISO SHA256）。</param>
    /// <param name="requiredBytes">导入所需空间。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>检查结果。</returns>
    public async Task<ImageCacheInspection> InspectAsync(
        string key,
        long requiredBytes,
        CancellationToken cancellationToken = default)
    {
        ValidateKey(key);
        ArgumentOutOfRangeException.ThrowIfNegative(requiredBytes);

        var entryDirectory = GetEntryDirectory(key);
        var freeBytes = GetFreeBytes();

        if (!Directory.Exists(entryDirectory))
        {
            return CheckSpace(
                key,
                entryDirectory,
                ImageCacheState.Miss,
                requiredBytes,
                freeBytes,
                "缓存未命中：导入时将写入 install 映像。");
        }

        var metadata = await ReadMetadataAsync(key, cancellationToken).ConfigureAwait(false);
        if (metadata is null)
        {
            return CheckSpace(
                key,
                entryDirectory,
                ImageCacheState.Invalid,
                requiredBytes,
                freeBytes,
                "缓存条目存在但 metadata.json 缺失或无法解析，必须整条重建。");
        }

        if (!string.Equals(metadata.IsoSha256, key, StringComparison.OrdinalIgnoreCase))
        {
            return CheckSpace(
                key,
                entryDirectory,
                ImageCacheState.Invalid,
                requiredBytes,
                freeBytes,
                "元数据记录的 ISO SHA256 与缓存键不一致，必须整条重建。");
        }

        if (metadata.Files.Count == 0)
        {
            return CheckSpace(
                key,
                entryDirectory,
                ImageCacheState.Invalid,
                requiredBytes,
                freeBytes,
                "元数据未记录任何文件，必须整条重建。");
        }

        foreach (var file in metadata.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filePath = ResolveRelative(entryDirectory, file.RelativePath);
            if (filePath is null || !File.Exists(filePath))
            {
                return CheckSpace(
                    key,
                    entryDirectory,
                    ImageCacheState.Invalid,
                    requiredBytes,
                    freeBytes,
                    "缓存文件缺失：" + file.RelativePath);
            }

            var length = new FileInfo(filePath).Length;
            if (length != file.SizeBytes)
            {
                return CheckSpace(
                    key,
                    entryDirectory,
                    ImageCacheState.Invalid,
                    requiredBytes,
                    freeBytes,
                    "缓存文件大小与元数据不一致：" + file.RelativePath);
            }

            var actual = await ImageHasher.ComputeSha256Async(filePath, null, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return CheckSpace(
                    key,
                    entryDirectory,
                    ImageCacheState.Invalid,
                    requiredBytes,
                    freeBytes,
                    "缓存文件哈希校验失败：" + file.RelativePath);
            }
        }

        return new ImageCacheInspection(
            key,
            entryDirectory,
            ImageCacheState.Valid,
            requiredBytes,
            freeBytes,
            "缓存命中且元数据与实际文件哈希校验一致。");
    }

    /// <summary>读取元数据。</summary>
    /// <param name="key">缓存键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>元数据；缺失或损坏时为 null。</returns>
    public async Task<WimCacheMetadata?> ReadMetadataAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        var path = GetMetadataPath(key);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<WimCacheMetadata>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>保存元数据（原子替换）。</summary>
    /// <param name="key">缓存键。</param>
    /// <param name="metadata">元数据。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task SaveMetadataAsync(
        string key,
        WimCacheMetadata metadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var entryDirectory = GetEntryDirectory(key);
        Directory.CreateDirectory(entryDirectory);
        var path = GetMetadataPath(key);
        var temp = path + ".tmp";
        var json = JsonSerializer.Serialize(metadata, JsonOptions);
        await File.WriteAllTextAsync(temp, json, cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>把源文件导入条目目录并返回其 SHA256。</summary>
    /// <param name="key">缓存键。</param>
    /// <param name="sourceFilePath">源文件。</param>
    /// <param name="relativePath">条目内相对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入文件的 SHA256。</returns>
    public async Task<string> ImportFileAsync(
        string key,
        string sourceFilePath,
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var entryDirectory = GetEntryDirectory(key);
        var target = ResolveRelative(entryDirectory, relativePath)
            ?? throw new ArgumentException("relativePath 必须是条目内的安全相对路径。", nameof(relativePath));
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using (var source = new FileStream(
            sourceFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            useAsync: true))
        await using (var destination = new FileStream(
            target,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            1024 * 1024,
            useAsync: true))
        {
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }

        return await ImageHasher.ComputeSha256Async(target, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>登记部署计划引用；被引用条目禁止删除。</summary>
    /// <param name="key">缓存键。</param>
    /// <param name="planId">计划标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task AddReferenceAsync(
        string key,
        string planId,
        CancellationToken cancellationToken = default)
    {
        ValidateKey(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        lock (_gate)
        {
            var references = ReadReferences();
            if (!references.TryGetValue(key, out var plans))
            {
                plans = [];
                references[key] = plans;
            }

            if (!plans.Contains(planId, StringComparer.Ordinal))
            {
                plans.Add(planId);
            }

            WriteReferences(references);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>获取引用指定缓存键的计划。</summary>
    /// <param name="key">缓存键。</param>
    /// <returns>计划标识列表。</returns>
    public IReadOnlyList<string> GetReferences(string key)
    {
        ValidateKey(key);
        lock (_gate)
        {
            return ReadReferences().TryGetValue(key, out var plans)
                ? plans.ToArray()
                : [];
        }
    }

    /// <summary>清理缓存；被部署计划引用的条目拒绝删除。</summary>
    /// <param name="keys">要删除的键；null 表示全部。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>清理结果。</returns>
    public async Task<CacheCleanResult> CleanAsync(
        IReadOnlyCollection<string>? keys = null,
        CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var deleted = new List<string>();
        var blocked = new List<string>();
        var missing = new List<string>();
        List<string> targets;
        if (keys is null)
        {
            targets = Directory.Exists(RootDirectory)
                ? Directory.GetDirectories(RootDirectory)
                    .Select(Path.GetFileName)
                    .Where(name => IsValidKey(name))
                    .Select(name => name!)
                    .ToList()
                : [];
        }
        else
        {
            targets = keys.Select(key =>
            {
                ValidateKey(key);
                return key;
            }).ToList();
        }

        lock (_gate)
        {
            var references = ReadReferences();
            foreach (var key in targets)
            {
                var entryDirectory = GetEntryDirectory(key);
                if (!Directory.Exists(entryDirectory))
                {
                    missing.Add(key);
                    continue;
                }

                if (references.TryGetValue(key, out var plans) && plans.Count > 0)
                {
                    blocked.Add(key);
                    continue;
                }

                Directory.Delete(entryDirectory, recursive: true);
                deleted.Add(key);
            }

            if (deleted.Count > 0)
            {
                foreach (var key in deleted)
                {
                    references.Remove(key);
                }

                WriteReferences(references);
            }
        }

        return new CacheCleanResult(deleted, blocked, missing);
    }

    /// <summary>探测缓存根目录所在卷的可用空间。</summary>
    /// <returns>可用字节数；无法探测时为 null。</returns>
    public long? GetFreeBytes()
    {
        try
        {
            var current = new DirectoryInfo(RootDirectory);
            while (current is not null && !current.Exists)
            {
                current = current.Parent;
            }

            if (current is null)
            {
                return null;
            }

            return new DriveInfo(current.FullName).AvailableFreeSpace;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException)
        {
            return null;
        }
    }

    private static ImageCacheInspection CheckSpace(
        string key,
        string entryDirectory,
        ImageCacheState state,
        long requiredBytes,
        long? freeBytes,
        string message)
    {
        if (freeBytes is { } free && free < requiredBytes)
        {
            return new ImageCacheInspection(
                key,
                entryDirectory,
                ImageCacheState.SpaceBlocked,
                requiredBytes,
                freeBytes,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"缓存盘空间不足：需要 {requiredBytes / (1024d * 1024 * 1024):0.#} GB，可用 {free / (1024d * 1024 * 1024):0.#} GB。"));
        }

        return new ImageCacheInspection(key, entryDirectory, state, requiredBytes, freeBytes, message);
    }

    private static string? ResolveRelative(string entryDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath)
            || relativePath.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(entryDirectory, relativePath));
        var prefix = Path.GetFullPath(entryDirectory) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private Dictionary<string, List<string>> ReadReferences()
    {
        var path = Path.Combine(RootDirectory, ReferencesFileName);
        if (!File.Exists(path))
        {
            return new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }

        try
        {
            var json = File.ReadAllText(path);
            var data = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json, JsonOptions);
            return data is null
                ? new Dictionary<string, List<string>>(StringComparer.Ordinal)
                : new Dictionary<string, List<string>>(data, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }
    }

    private void WriteReferences(Dictionary<string, List<string>> references)
    {
        Directory.CreateDirectory(RootDirectory);
        var path = Path.Combine(RootDirectory, ReferencesFileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(references, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    private static void ValidateKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!IsValidKey(key))
        {
            throw new ArgumentException("缓存键必须是 64 位小写十六进制 SHA256。", nameof(key));
        }
    }

    [GeneratedRegex("^[a-f0-9]{64}$")]
    private static partial Regex KeyRegex();
}
