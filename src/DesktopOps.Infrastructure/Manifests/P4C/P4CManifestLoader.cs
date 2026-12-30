using System.Globalization;
using System.Text.RegularExpressions;
using DesktopOps.Core.Deployment;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Manifests.P4C;

/// <summary>加载并严格校验 manifests/p4c/*.yaml；任何非法项都使加载失败（fail-closed）。</summary>
public static partial class P4CManifestLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private static readonly HashSet<string> DeployModes = new(StringComparer.Ordinal)
    {
        "F", "C", "R"
    };

    private static readonly HashSet<string> FeatureSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "sxs"
    };

    /// <summary>加载清单目录。</summary>
    /// <param name="rootDirectory">manifests/p4c 目录。</param>
    /// <returns>已校验清单集合。</returns>
    /// <exception cref="P4CManifestException">任何清单非法或缺失。</exception>
    public static P4CManifestSet Load(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        var root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(root))
        {
            throw new P4CManifestException(root, "清单目录不存在。");
        }

        var deploy = LoadFile<P4CDeployManifest>(root, "deploy.yaml", "p4c.deploy");
        ValidateDeploy(deploy, "deploy.yaml");

        var features = LoadFile<P4CFeaturesManifest>(root, "features.yaml", "p4c.features");
        ValidateFeatures(features, "features.yaml");

        return new P4CManifestSet
        {
            RootDirectory = root,
            Deploy = deploy,
            Features = features
        };
    }

    private static T LoadFile<T>(string root, string fileName, string expectedKind)
        where T : class
    {
        var path = Path.Combine(root, fileName);
        if (!File.Exists(path))
        {
            throw new P4CManifestException(fileName, "必需清单文件缺失。");
        }

        T? value;
        try
        {
            using var reader = File.OpenText(path);
            value = Deserializer.Deserialize<T>(reader);
        }
        catch (YamlException exception)
        {
            throw new P4CManifestException(
                fileName,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (value is null)
        {
            throw new P4CManifestException(fileName, "清单内容为空。");
        }

        var kind = (value as P4CDeployManifest)?.Kind ?? (value as P4CFeaturesManifest)?.Kind;
        if (!string.Equals(kind, expectedKind, StringComparison.Ordinal))
        {
            throw new P4CManifestException(fileName, "kind 必须为 " + expectedKind + "。");
        }

        return value;
    }

    private static void ValidateDeploy(P4CDeployManifest deploy, string file)
    {
        if (deploy.SchemaVersion != 1)
        {
            throw new P4CManifestException(file, "schemaVersion 必须为 1。");
        }

        ValidateMetadata(deploy.Metadata, file);

        var mode = deploy.Mode ?? throw new P4CManifestException(file, "mode 段缺失。");
        if (string.IsNullOrWhiteSpace(mode.Default) || !DeployModes.Contains(mode.Default))
        {
            throw new P4CManifestException(file, "mode.default 必须是 F/C/R 之一。");
        }

        if (mode.Allowed.Count == 0)
        {
            throw new P4CManifestException(file, "mode.allowed 不能为空。");
        }

        foreach (var allowed in mode.Allowed)
        {
            if (!DeployModes.Contains(allowed))
            {
                throw new P4CManifestException(file, "mode.allowed 含非法方案：" + allowed);
            }
        }

        if (!mode.Allowed.Contains(mode.Default, StringComparer.Ordinal))
        {
            throw new P4CManifestException(file, "mode.default 必须包含在 mode.allowed 中。");
        }

        var partitioning = deploy.Partitioning
            ?? throw new P4CManifestException(file, "partitioning 段缺失。");
        if (partitioning.EspMinimumSizeMb < P4CDeployPolicy.EspMinimumSizeMb)
        {
            throw new P4CManifestException(
                file,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"partitioning.espMinimumSizeMb 不得低于硬下限 {P4CDeployPolicy.EspMinimumSizeMb}。"));
        }

        if (partitioning.MsrSizeMb < P4CDeployPolicy.MsrSizeMb)
        {
            throw new P4CManifestException(file, "partitioning.msrSizeMb 不得低于 16。");
        }

        if (partitioning.WindowsMinimumSizeGb < P4CDeployPolicy.WindowsMinimumSizeGb)
        {
            throw new P4CManifestException(file, "partitioning.windowsMinimumSizeGb 不得低于 20。");
        }

        if (partitioning.RecoveryMinimumSizeMb < P4CDeployPolicy.RecoveryMinimumSizeMb)
        {
            throw new P4CManifestException(file, "partitioning.recoveryMinimumSizeMb 不得低于 990。");
        }

        if (partitioning.RecoveryMinimumFreeMb < P4CDeployPolicy.RecoveryMinimumFreeMb)
        {
            throw new P4CManifestException(file, "partitioning.recoveryMinimumFreeMb 不得低于 250。");
        }

        var image = deploy.Image ?? throw new P4CManifestException(file, "image 段缺失。");
        ValidateRelativePath(image.WimRelativePath, file, "image.wimRelativePath");
        ValidateRelativePath(image.EsdRelativePath, file, "image.esdRelativePath");
        ValidateRelativePath(image.SxsRelativePath, file, "image.sxsRelativePath");
        if (image.AllowEsdConvert)
        {
            throw new P4CManifestException(
                file,
                "image.allowEsdConvert 未获批准，必须为 false（esd 直接 /Apply-Image，不转换）。");
        }

        var cache = deploy.Cache ?? throw new P4CManifestException(file, "cache 段缺失。");
        if (string.IsNullOrWhiteSpace(cache.DirectoryName) || !DirectoryNameRegex().IsMatch(cache.DirectoryName))
        {
            throw new P4CManifestException(file, "cache.directoryName 只能包含 1-32 位小写字母、数字、点、下划线或短横线。");
        }

        if (cache.SpaceMarginPercent is < 0 or > 50)
        {
            throw new P4CManifestException(file, "cache.spaceMarginPercent 必须在 0-50 之间。");
        }

        var confirm = deploy.Confirm ?? throw new P4CManifestException(file, "confirm 段缺失。");
        if (!string.IsNullOrWhiteSpace(confirm.LegacyBcdOverwriteToken))
        {
            throw new P4CManifestException(
                file,
                "confirm.bcdOverwriteToken 已废弃（旧静态口令不再接受）：请改用 confirm.bcdApprovalMode: "
                + P4CDeployPolicy.BcdApprovalMode + "。");
        }

        if (!string.Equals(confirm.BcdApprovalMode, P4CDeployPolicy.BcdApprovalMode, StringComparison.Ordinal))
        {
            throw new P4CManifestException(
                file,
                "confirm.bcdApprovalMode 必须为 " + P4CDeployPolicy.BcdApprovalMode + "。");
        }

        if (!string.Equals(confirm.RTokenFormat, P4CDeployPolicy.RTokenFormat, StringComparison.Ordinal))
        {
            throw new P4CManifestException(file, "confirm.rTokenFormat 必须为 " + P4CDeployPolicy.RTokenFormat + "。");
        }

        var stage = deploy.Stage
            ?? throw new P4CManifestException(file, "stage 段缺失（闸门 3 实跑参数必须固化）。");
        ValidateStage(stage, confirm, file);
    }

    private static void ValidateStage(P4CStageManifest stage, P4CConfirmManifest confirm, string file)
    {
        if (stage.ShareUnc is null || !ShareUncRegex().IsMatch(stage.ShareUnc))
        {
            throw new P4CManifestException(file, "stage.shareUnc 必须是 \\\\<主机>\\<共享名> 形式的 UNC 路径。");
        }

        ValidateDriveLetter(stage.ShareLetter, file, "stage.shareLetter");
        ValidateDriveLetter(stage.WindowsLetter, file, "stage.windowsLetter");
        ValidateDriveLetter(stage.EspLetter, file, "stage.espLetter");
        if (new[] { stage.ShareLetter, stage.WindowsLetter, stage.EspLetter }
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3)
        {
            throw new P4CManifestException(file, "stage 的共享/Windows/ESP 盘符不得重复。");
        }

        if (stage.WindowsLabel is null || !WindowsLabelRegex().IsMatch(stage.WindowsLabel))
        {
            throw new P4CManifestException(file, "stage.windowsLabel 只能包含 1-11 位字母、数字、空格、点、下划线或短横线（diskpart 卷标限制）。");
        }

        if (stage.Discriminator is null || !StageDiscriminatorRegex().IsMatch(stage.Discriminator))
        {
            throw new P4CManifestException(file, "stage.discriminator 只能包含字母、数字、点、下划线或中日韩字符（1-32 位，不允许空格或短横线）。");
        }

        var target = stage.Target ?? throw new P4CManifestException(file, "stage.target 段缺失。");
        if (target.Disk is null or < 0)
        {
            throw new P4CManifestException(file, "stage.target.disk 必须为非负整数。");
        }

        if (target.WindowsPartition is null or < 1)
        {
            throw new P4CManifestException(file, "stage.target.windowsPartition 必须为 >=1 的整数。");
        }

        if (target.EspPartition is null or < 1)
        {
            throw new P4CManifestException(file, "stage.target.espPartition 必须为 >=1 的整数。");
        }

        if (target.WindowsSizeGb is null || target.WindowsSizeGb < P4CDeployPolicy.WindowsMinimumSizeGb)
        {
            throw new P4CManifestException(
                file,
                "stage.target.windowsSizeGb 不得低于硬下限 " + P4CDeployPolicy.WindowsMinimumSizeGb + "。");
        }

        if (stage.Index is null or < 1)
        {
            throw new P4CManifestException(file, "stage.index 必须为 >=1 的映像索引。");
        }

        var media = stage.Media ?? throw new P4CManifestException(file, "stage.media 段缺失。");
        if (string.IsNullOrWhiteSpace(media.FileName)
            || !media.FileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)
            || media.FileName.Contains('\\')
            || media.FileName.Contains('/'))
        {
            throw new P4CManifestException(file, "stage.media.fileName 必须是 .iso 文件名（不得包含路径分隔符）。");
        }

        if (media.Sha256 is null || !Sha256Regex().IsMatch(media.Sha256))
        {
            throw new P4CManifestException(file, "stage.media.sha256 必须是 64 位小写十六进制。");
        }

        if (media.SizeBytes is null or <= 0)
        {
            throw new P4CManifestException(file, "stage.media.sizeBytes 必须为正整数。");
        }

        if (string.IsNullOrWhiteSpace(media.Edition))
        {
            throw new P4CManifestException(file, "stage.media.edition 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(confirm.RTokenExpected))
        {
            throw new P4CManifestException(file, "confirm.rTokenExpected 缺失（闸门 3 主确认串必须固化）。");
        }

        var derivedToken = DeployConfirmTokens.BuildRToken(
            target.Disk.Value,
            target.WindowsPartition.Value,
            stage.Discriminator,
            target.WindowsSizeGb.Value * 1024L * 1024 * 1024);
        if (!string.Equals(confirm.RTokenExpected, derivedToken, StringComparison.Ordinal))
        {
            throw new P4CManifestException(
                file,
                "confirm.rTokenExpected 与 stage 四要素推导不一致，期望 " + derivedToken + "。");
        }
    }

    private static void ValidateDriveLetter(string? value, string file, string field)
    {
        if (value is null || !DriveLetterRegex().IsMatch(value))
        {
            throw new P4CManifestException(file, field + " 必须是单个大写盘符（如 W:）。");
        }
    }

    private static void ValidateFeatures(P4CFeaturesManifest features, string file)
    {
        if (features.SchemaVersion != 1)
        {
            throw new P4CManifestException(file, "schemaVersion 必须为 1。");
        }

        ValidateMetadata(features.Metadata, file);
        if (features.Features.Count == 0)
        {
            throw new P4CManifestException(file, "features 不能为空。");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in features.Features)
        {
            if (string.IsNullOrWhiteSpace(item.Name) || !FeatureNameRegex().IsMatch(item.Name))
            {
                throw new P4CManifestException(file, "feature.name 非法：" + item.Name);
            }

            if (!names.Add(item.Name))
            {
                throw new P4CManifestException(file, "feature.name 重复：" + item.Name);
            }

            if (item.Source is null || !FeatureSources.Contains(item.Source))
            {
                throw new P4CManifestException(file, "feature.source 仅支持 sxs：" + item.Name);
            }

            if (item.AllowOnline)
            {
                throw new P4CManifestException(file, "feature.allowOnline 必须为 false（禁止联网下载）：" + item.Name);
            }

            if (item.BlockOnMissing)
            {
                throw new P4CManifestException(file, "feature.blockOnMissing 必须为 false（缺源跳过不阻断）：" + item.Name);
            }
        }
    }

    private static void ValidateMetadata(P4CMetadata? metadata, string file)
    {
        if (metadata is null)
        {
            throw new P4CManifestException(file, "metadata 段缺失。");
        }

        if (string.IsNullOrWhiteSpace(metadata.Id))
        {
            throw new P4CManifestException(file, "metadata.id 不能为空。");
        }

        if (!metadata.RequiresApproval)
        {
            throw new P4CManifestException(file, "metadata.requiresApproval 必须为 true。");
        }
    }

    private static void ValidateRelativePath(string? value, string file, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || Path.IsPathRooted(value)
            || value.Contains("..", StringComparison.Ordinal)
            || value.Contains(':', StringComparison.Ordinal)
            || value.StartsWith('/') || value.StartsWith('\\'))
        {
            throw new P4CManifestException(file, field + " 必须是 ISO 内的相对路径。");
        }
    }

    [GeneratedRegex("^[a-z0-9._-]{1,32}$")]
    private static partial Regex DirectoryNameRegex();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex FeatureNameRegex();

    [GeneratedRegex(@"^\\\\[^\\\s]+\\[^\\\s]+$")]
    private static partial Regex ShareUncRegex();

    [GeneratedRegex("^[A-Z]:$")]
    private static partial Regex DriveLetterRegex();

    [GeneratedRegex("^[A-Za-z0-9 ._-]{1,11}$")]
    private static partial Regex WindowsLabelRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._\u4e00-\u9fff]{1,32}$")]
    private static partial Regex StageDiscriminatorRegex();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Regex();
}
