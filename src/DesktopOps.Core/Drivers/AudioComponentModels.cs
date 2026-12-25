namespace DesktopOps.Core.Drivers;

/// <summary>音频组件分层判定结果。</summary>
public enum AudioComponentKind
{
    /// <summary>非音频设备驱动（不影响现有离线注入）。</summary>
    NotAudio,

    /// <summary>声卡功能驱动本体，可离线注入保证进系统有声。</summary>
    AudioFunction,

    /// <summary>音效后处理/伴侣组件或归属不明音频包，必须延后首登安装。</summary>
    AudioCompanion
}

/// <summary>audio-companion.yaml 中的一条识别规则。</summary>
public sealed record AudioCompanionRule(
    string Id,
    string Category,
    IReadOnlyList<string> InfNameContains,
    IReadOnlyList<string> ProviderContains,
    IReadOnlyList<string> ServiceContains,
    IReadOnlyList<string> FileNames,
    bool SplitVerified,
    string? SplitEvidence);

/// <summary>audio-companion.yaml 清单模型。</summary>
public sealed record AudioCompanionManifest(
    IReadOnlyList<string> DeviceClasses,
    IReadOnlyList<string> DevicePathContains,
    IReadOnlyList<AudioCompanionRule> Rules,
    string MixedOrUnknownDefault);

/// <summary>单个驱动包的音频分层判定结果。</summary>
public sealed record AudioClassification(
    AudioComponentKind Kind,
    IReadOnlyList<string> MatchedRuleIds,
    string Reason,
    IReadOnlyList<string> FunctionInfNames,
    IReadOnlyList<string> CompanionInfNames);

/// <summary>音频/音效伴侣分类器：功能驱动可离线，伴侣或混合/不明包保守延后。</summary>
public class AudioComponentClassifier
{
    private readonly AudioCompanionManifest _manifest;

    /// <summary>创建分类器。</summary>
    public AudioComponentClassifier(AudioCompanionManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _manifest = manifest;
    }

    /// <summary>判定单个已导出驱动包（按 inf 名、设备类、硬件路径及目录内实际文件名综合判定）。</summary>
    public AudioClassification ClassifyPackage(
        string infName,
        string provider,
        string className,
        IReadOnlyList<string> hardwareIds,
        IEnumerable<string>? directoryFileNames = null)
    {
        var files = (directoryFileNames ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var isAudioClass = _manifest.DeviceClasses.Any(item =>
            string.Equals(item, className, StringComparison.OrdinalIgnoreCase));
        var isAudioPath = hardwareIds.Any(id => _manifest.DevicePathContains.Any(token =>
            !string.IsNullOrWhiteSpace(token) && id.Contains(token, StringComparison.OrdinalIgnoreCase)));
        var functionRules = _manifest.Rules.Where(r => IsCategory(r, "function")).ToList();
        var companionRules = _manifest.Rules.Where(r => IsCategory(r, "companion")).ToList();

        var matchedFunction = functionRules
            .Where(rule => MatchesMetadata(rule, infName, provider, files))
            .ToList();
        var matchedCompanion = companionRules
            .Where(rule => MatchesMetadata(rule, infName, provider, files))
            .ToList();

        if (!isAudioClass && !isAudioPath && matchedFunction.Count == 0 && matchedCompanion.Count == 0)
        {
            return new AudioClassification(AudioComponentKind.NotAudio, [], "非音频类驱动", [], []);
        }

        if (matchedCompanion.Count > 0)
        {
            return new AudioClassification(
                AudioComponentKind.AudioCompanion,
                matchedCompanion.Select(r => r.Id).ToList(),
                "命中音效伴侣规则：" + string.Join(",", matchedCompanion.Select(r => r.Id)),
                [],
                [infName]);
        }

        var companionFileHit = companionRules
            .SelectMany(rule => rule.FileNames)
            .Where(keyword => !string.IsNullOrWhiteSpace(keyword))
            .Any(keyword => files.Any(file => file.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        if (companionFileHit)
        {
            return new AudioClassification(
                AudioComponentKind.AudioCompanion,
                [],
                "音频目录内存在音效伴侣文件特征（APO/服务/控制台等），保守整包延后",
                [],
                [infName]);
        }

        if (matchedFunction.Count > 0)
        {
            var ids = matchedFunction.Select(r => r.Id).ToList();
            var allSplit = matchedFunction.All(r => r.SplitVerified);
            return new AudioClassification(
                AudioComponentKind.AudioFunction,
                ids,
                "命中声卡功能驱动规则" + (allSplit ? "（splitVerified）" : string.Empty),
                [infName],
                []);
        }

        return new AudioClassification(
            AudioComponentKind.AudioCompanion,
            [],
            string.IsNullOrWhiteSpace(_manifest.MixedOrUnknownDefault)
                ? "音频驱动归属不明：按保守默认整包延后首登"
                : _manifest.MixedOrUnknownDefault,
            [],
            [infName]);
    }

    /// <summary>对用户自备离线目录做目录级保守分类（p4c 用户驱动同样受此门禁约束）。</summary>
    /// <remarks>目录下任一 inf 判为 AudioCompanion，或目录内含伴侣文件特征，则整目录归为 AudioCompanion。</remarks>
    public AudioClassification ClassifyDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return new AudioClassification(AudioComponentKind.AudioCompanion, [], "目录不存在（保守延后校验）", [], []);
        }

        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToList();
        var infs = files.Where(name => name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).ToList();
        if (infs.Count == 0)
        {
            return new AudioClassification(AudioComponentKind.NotAudio, [], "目录内无 inf", [], []);
        }

        var anyCompanion = false;
        var audioFunctionInfs = new List<string>();
        foreach (var inf in infs)
        {
            var provider = TryReadInfProvider(Path.Combine(FindInfFolder(directory, inf), inf));
            var result = ClassifyPackage(inf, provider, string.Empty, [], files);
            if (result.Kind == AudioComponentKind.AudioCompanion)
            {
                anyCompanion = true;
            }
            else if (result.Kind == AudioComponentKind.AudioFunction)
            {
                audioFunctionInfs.Add(inf);
            }
        }

        if (audioFunctionInfs.Count > 0)
        {
            // 仅当清单对该功能规则显式标注 splitVerified 时，允许拆分为离线功能 inf + 首登伴侣；否则整目录延后。
            var canSplit = _manifest.Rules.Any(r =>
                IsCategory(r, "function") && r.SplitVerified && audioFunctionInfs.Count == infs.Count);
            if (canSplit)
            {
                return new AudioClassification(
                    AudioComponentKind.AudioFunction,
                    [],
                    "splitVerified 已实测拆分：功能 inf 离线，伴侣另走首登",
                    audioFunctionInfs,
                    []);
            }

            return new AudioClassification(
                AudioComponentKind.AudioCompanion,
                [],
                "目录混含声卡功能与音效/其他 inf：未标注 splitVerified，整目录保守延后",
                [],
                infs);
        }

        if (anyCompanion)
        {
            return new AudioClassification(AudioComponentKind.AudioCompanion, [], "目录含音效伴侣 inf", [], infs);
        }

        return new AudioClassification(AudioComponentKind.NotAudio, [], "非音频目录", [], []);
    }

    private static string FindInfFolder(string root, string infName)
    {
        var path = Directory.EnumerateFiles(root, infName, SearchOption.AllDirectories).FirstOrDefault();
        return path is null ? root : Path.GetDirectoryName(path) ?? root;
    }

    private static string TryReadInfProvider(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            foreach (var line in File.ReadLines(path))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("Provider", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                {
                    var value = trimmed[(trimmed.IndexOf('=') + 1)..].Trim().Trim('"');
                    return value;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return string.Empty;
    }

    private static bool IsCategory(AudioCompanionRule rule, string category)
        => string.Equals(rule.Category, category, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesMetadata(
        AudioCompanionRule rule,
        string infName,
        string provider,
        IReadOnlyList<string> files)
    {
        if (rule.InfNameContains.Count > 0 && ContainsAny(infName, rule.InfNameContains))
        {
            return true;
        }

        if (rule.ProviderContains.Count > 0 && ContainsAny(provider, rule.ProviderContains))
        {
            return true;
        }

        if (rule.FileNames.Count > 0 && rule.InfNameContains.Count == 0 && rule.ProviderContains.Count == 0)
        {
            return false;
        }

        return rule.ServiceContains.Count > 0
            && rule.InfNameContains.Count == 0
            && rule.ProviderContains.Count == 0
            && ContainsAny(string.Join(' ', files), rule.ServiceContains);
    }

    private static bool ContainsAny(string haystack, IReadOnlyList<string> needles)
        => !string.IsNullOrEmpty(haystack) && needles.Any(n =>
            !string.IsNullOrWhiteSpace(n) && haystack.Contains(n, StringComparison.OrdinalIgnoreCase));
}

/// <summary>驱动组件分类器（附件规格命名）：继承音频/音效伴侣分类逻辑，供流水线与调用方统一使用。</summary>
public sealed class DriverComponentClassifier : AudioComponentClassifier
{
    public DriverComponentClassifier(AudioCompanionManifest manifest) : base(manifest)
    {
    }
}
