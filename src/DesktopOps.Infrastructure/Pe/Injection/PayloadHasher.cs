using System.Security.Cryptography;
using System.Text;

namespace DesktopOps.Infrastructure.Pe.Injection;

/// <summary>注入指纹计算：载荷树哈希 + 钩子哈希 + 钩子阶段，聚合为唯一指纹。</summary>
public static class PayloadHasher
{
    /// <summary>计算目录树哈希（按相对路径排序、逐文件 SHA256、聚合），与 WIM 构建器的载荷树哈希口径一致。</summary>
    /// <param name="sourceRoot">目录根。</param>
    /// <returns>十六进制树哈希。</returns>
    public static string ComputeTreeHash(string sourceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRoot);
        var root = Path.GetFullPath(sourceRoot);
        var entries = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            entries.Add(relative + "|" + ComputeFileSha256(file));
        }

        entries.Sort(StringComparer.Ordinal);
        using var treeHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        treeHash.AppendData(Encoding.UTF8.GetBytes(string.Join('\n', entries)));
        return Convert.ToHexStringLower(treeHash.GetHashAndReset());
    }

    /// <summary>计算注入指纹：载荷树哈希 + 钩子 SHA256 + 钩子阶段。</summary>
    /// <param name="payloadDirectory">载荷目录（可为空，表示仅注入钩子）。</param>
    /// <param name="hookAssetPath">钩子脚本路径。</param>
    /// <param name="hookStage">钩子阶段。</param>
    /// <returns>十六进制指纹。</returns>
    public static string ComputeInjectFingerprint(
        string? payloadDirectory,
        string hookAssetPath,
        string hookStage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hookAssetPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(hookStage);

        var payloadHash = string.IsNullOrWhiteSpace(payloadDirectory)
            ? string.Empty
            : ComputeTreeHash(payloadDirectory);
        var hookHash = ComputeFileSha256(hookAssetPath);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(payloadHash + "\n" + hookHash + "\n" + hookStage));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }
}
