using System.Globalization;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Logging;
using DesktopOps.Infrastructure.Paths;

namespace DesktopOps.Cli.Commands;

/// <summary>CLI 运行时装配：日志、路径查找。</summary>
internal static class CliRuntime
{
    /// <summary>创建文件日志与结构化日志器；调用方负责释放返回值。</summary>
    /// <param name="logger">结构化日志器。</param>
    /// <returns>日志 sink。</returns>
    public static IDisposable CreateLogger(out IStructuredLogger logger)
    {
        var paths = DesktopOpsPaths.CreateDefault();
        var logFile = Path.Combine(
            paths.LogDirectory,
            "cli-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
        var sink = new JsonLineFileLogSink(logFile);
        logger = new StructuredLogger([sink]);
        return sink;
    }

    /// <summary>从当前目录向上查找仓库内相对目录（开发机运行用）。</summary>
    /// <param name="relativePath">相对路径（如 manifests/p4c）。</param>
    /// <returns>存在的绝对目录。</returns>
    public static string FindRepositoryDirectory(string relativePath)
        => TryFindRepositoryDirectory(relativePath)
            ?? throw new UsageException("未找到目录 " + relativePath + "；请用参数显式指定。");

    /// <summary>从当前目录向上查找仓库内相对目录；不存在时返回 null（发布单文件场景）。</summary>
    /// <param name="relativePath">相对路径（如 manifests/p4c）。</param>
    /// <returns>存在的绝对目录；不存在时为 null。</returns>
    public static string? TryFindRepositoryDirectory(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
