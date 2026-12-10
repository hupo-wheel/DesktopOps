using System.Globalization;
using System.Text;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>本机只读磁盘探测：以管理员 PowerShell 执行 EspProbeScripts.Layout 并解析 JSON。</summary>
public sealed class LocalDiskProbe
{
    private const string PowerShellFileName = "powershell.exe";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(2);

    private readonly IProcessRunner _processRunner;

    /// <summary>创建本机探测器。</summary>
    /// <param name="processRunner">进程执行器（必须经抽象以便 mock 与日志）。</param>
    public LocalDiskProbe(IProcessRunner processRunner)
    {
        ArgumentNullException.ThrowIfNull(processRunner);
        _processRunner = processRunner;
    }

    /// <summary>执行只读探测并返回快照。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>磁盘布局快照。</returns>
    /// <exception cref="EspProbeException">探测失败、超时或 JSON 非法。</exception>
    public async Task<EspProbeSnapshot> RunAsync(CancellationToken cancellationToken = default)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(BuildProbeCommand()));
        var result = await _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = PowerShellFileName,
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

        if (result.TimedOut)
        {
            throw new EspProbeException(string.Create(
                CultureInfo.InvariantCulture,
                $"本机磁盘探测超时（{ProbeTimeout.TotalSeconds:0} 秒）。"));
        }

        if (result.ExitCode != 0)
        {
            throw new EspProbeException(string.Create(
                CultureInfo.InvariantCulture,
                $"本机磁盘探测失败（退出码 {result.ExitCode}）：{Truncate(result.StandardError)}"));
        }

        return EspProbeParser.Parse(ExtractJson(result.StandardOutput));
    }

    // Layout 只产生对象本身，必须在其输出上补 ConvertTo-Json，否则拿到的是控制台
    // 格式化文本（@{...}），远程路径由 RemoteScriptBuilder 做同样的序列化。
    private static string BuildProbeCommand()
        => "$ErrorActionPreference = 'Stop'" + Environment.NewLine
            + "$result = & {" + Environment.NewLine
            + EspProbeScripts.Layout + Environment.NewLine
            + "}" + Environment.NewLine
            + "if ($null -eq $result) { throw '磁盘探测没有输出。' }" + Environment.NewLine
            + "$result | ConvertTo-Json -Depth 8 -Compress";

    private static string ExtractJson(string output)
    {
        var start = output.IndexOf('{', StringComparison.Ordinal);
        var end = output.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new EspProbeException("本机磁盘探测输出中未找到 JSON。");
        }

        return output[start..(end + 1)];
    }

    private static string Truncate(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= 500 ? trimmed : trimmed[..500] + "…";
    }
}
