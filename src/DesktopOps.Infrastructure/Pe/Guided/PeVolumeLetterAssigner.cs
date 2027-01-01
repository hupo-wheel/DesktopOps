using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>PE 内磁盘联机/补盘符结果。</summary>
/// <param name="Attempted">是否执行过 diskpart（False 表示只读探测即确认无需变更）。</param>
/// <param name="OnlinedDisks">联机成功的磁盘数。</param>
/// <param name="AssignedLetters">新分配盘符的卷数。</param>
/// <param name="Notes">逐条说明（含失败原因）。</param>
public sealed record PeVolumeLetterOutcome(
    bool Attempted,
    int OnlinedDisks,
    int AssignedLetters,
    IReadOnlyList<string> Notes);

/// <summary>
/// PE 内磁盘联机 + 补盘符（best-effort，先于计划定位执行）。
/// BIOS 存储模式在注册引导后被改动（阵列/VMD ↔ AHCI）或 PE SAN policy 为 Offline 时，
/// 内置磁盘可能离线且无盘符，导致暂存目录与介质不可达；此处只读探测后按需联机并分配盘符。
/// 幂等：全部磁盘在线且全部卷有盘符时零变更调用。仅 PE 会话内生效，重启即失效。
/// </summary>
public sealed partial class PeVolumeLetterAssigner
{
    private const string DiskpartFileName = "diskpart.exe";

    private readonly IProcessRunner _runner;
    private readonly Func<string, bool> _fileExists;

    /// <summary>创建执行器。</summary>
    /// <param name="runner">进程执行器（diskpart 必须经抽象）。</param>
    /// <param name="fileExists">文件存在性探测（测试注入；缺省 File.Exists）。</param>
    public PeVolumeLetterAssigner(IProcessRunner runner, Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _fileExists = fileExists ?? File.Exists;
    }

    /// <summary>探测并（按需）联机磁盘、为无盘符卷分配盘符。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果（任何失败都不抛异常，仅记入 Notes）。</returns>
    public async Task<PeVolumeLetterOutcome> EnsureAsync(CancellationToken cancellationToken = default)
    {
        var notes = new List<string>();
        string probeScript;
        try
        {
            probeScript = WriteTempScript("probe", "list disk\r\nlist volume\r\nsan");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new PeVolumeLetterOutcome(false, 0, 0, ["无法写入 diskpart 探测脚本：" + exception.Message]);
        }

        var probe = await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = DiskpartFileName,
                Arguments = ["/s", probeScript],
                Timeout = TimeSpan.FromMinutes(3)
            },
            cancellationToken).ConfigureAwait(false);
        if (!probe.Succeeded)
        {
            return new PeVolumeLetterOutcome(true, 0, 0, [
                "diskpart 探测失败（退出码 " + probe.ExitCode.ToString(CultureInfo.InvariantCulture) + "）：跳过联机/补盘符。"]);
        }

        var offlineDisks = ParseOfflineDisks(probe.StandardOutput);
        var letterlessVolumes = ParseLetterlessVolumes(probe.StandardOutput);
        var usedLetters = ParseUsedLetters(probe.StandardOutput);
        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name.Length >= 2 ? drive.Name[0] : '\0';
            if (char.IsAsciiLetterUpper(letter))
            {
                usedLetters.Add(letter);
            }
        }

        if (offlineDisks.Count == 0 && letterlessVolumes.Count == 0)
        {
            return new PeVolumeLetterOutcome(false, 0, 0, ["所有磁盘在线且全部卷已有盘符：无需变更。"]);
        }

        var script = new StringBuilder();
        var assigned = 0;
        var onlined = 0;
        var available = new List<char>();
        for (var letter = 'D'; letter <= 'Z'; letter++)
        {
            if (!usedLetters.Contains(letter) && letter != 'X')
            {
                available.Add(letter);
            }
        }

        foreach (var disk in offlineDisks)
        {
            script.Append("select disk ").Append(disk.ToString(CultureInfo.InvariantCulture)).AppendLine();
            script.AppendLine("online disk");
            onlined++;
        }

        foreach (var volume in letterlessVolumes)
        {
            if (available.Count == 0)
            {
                notes.Add("盘符已用尽：仍有卷未分配盘符。");
                break;
            }

            var letter = available[0];
            available.RemoveAt(0);
            script.Append("select volume ").Append(volume.ToString(CultureInfo.InvariantCulture)).AppendLine();
            script.Append("assign letter=").Append(letter).AppendLine();
            assigned++;
        }

        if (script.Length == 0)
        {
            return new PeVolumeLetterOutcome(true, 0, 0, notes);
        }

        string changeScript;
        try
        {
            changeScript = WriteTempScript("assign", script.ToString());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new PeVolumeLetterOutcome(true, 0, 0, ["无法写入 diskpart 变更脚本：" + exception.Message]);
        }

        var change = await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = DiskpartFileName,
                Arguments = ["/s", changeScript],
                Timeout = TimeSpan.FromMinutes(5)
            },
            cancellationToken).ConfigureAwait(false);
        if (!change.Succeeded)
        {
            notes.Add("diskpart 联机/补盘符未全部成功（退出码 "
                + change.ExitCode.ToString(CultureInfo.InvariantCulture) + "），继续以现有盘符查找计划。");
        }

        TryDelete(probeScript);
        TryDelete(changeScript);
        return new PeVolumeLetterOutcome(
            true, onlined, assigned,
            notes.Count > 0 ? notes : [$"已联机 {onlined} 块磁盘，为 {assigned} 个卷分配盘符。"]);
    }

    /// <summary>解析离线磁盘编号。</summary>
    /// <param name="output">diskpart list disk 输出。</param>
    /// <returns>离线磁盘编号列表。</returns>
    public static IReadOnlyList<int> ParseOfflineDisks(string output)
    {
        var result = new List<int>();
        foreach (var line in EnumerateLines(output))
        {
            var match = ListDiskRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var state = match.Groups["status"].Value.Trim();
            if (!IsOnlineState(state))
            {
                result.Add(int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture));
            }
        }

        return result;
    }

    /// <summary>解析无盘符卷编号（LTR 列为 ---）。</summary>
    /// <param name="output">diskpart list volume 输出。</param>
    /// <returns>无盘符卷编号列表。</returns>
    public static IReadOnlyList<int> ParseLetterlessVolumes(string output)
    {
        var result = new List<int>();
        foreach (var line in EnumerateLines(output))
        {
            var match = ListVolumeRegex().Match(line);
            if (match.Success && match.Groups["letter"].Value.Trim() == "---")
            {
                result.Add(int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture));
            }
        }

        return result;
    }

    /// <summary>解析已占用盘符。</summary>
    /// <param name="output">diskpart list volume 输出。</param>
    /// <returns>已占用字母集合。</returns>
    public static ISet<char> ParseUsedLetters(string output)
    {
        var letters = new HashSet<char>();
        foreach (var line in EnumerateLines(output))
        {
            var match = ListVolumeRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var letter = match.Groups["letter"].Value.Trim();
            if (letter.Length == 1 && char.IsAsciiLetterUpper(letter[0]))
            {
                letters.Add(letter[0]);
            }
        }

        return letters;
    }

    private static bool IsOnlineState(string state)
        // 中英文回显均容忍：Online/在线；离线/Offline。
        => state.Contains("Online", StringComparison.OrdinalIgnoreCase)
            || state.Contains("在线", StringComparison.Ordinal);

    private static string[] EnumerateLines(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        return output.Split('\n');
    }

    private string WriteTempScript(string stage, string content)
    {
        var directory = Path.Combine(Path.GetTempPath(), "DesktopOpsPE");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"pe-volume-{stage}-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        if (!_fileExists(path))
        {
            throw new IOException("diskpart 脚本写入后不可见：" + path);
        }

        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"^\s*Disk\s+(?<number>\d{1,3})\s+(?<status>[^\r\n]*)", RegexOptions.IgnoreCase)]
    private static partial Regex ListDiskRegex();

    [GeneratedRegex(@"^\s*Volume\s+(?<number>\d{1,3})\s+(?<letter>\S{1,11})\s", RegexOptions.IgnoreCase)]
    private static partial Regex ListVolumeRegex();
}
