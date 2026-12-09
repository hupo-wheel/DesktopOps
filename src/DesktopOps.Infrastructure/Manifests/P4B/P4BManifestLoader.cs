using System.Security.Cryptography;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Manifests.P4B;

/// <summary>加载并严格校验 manifests/p4b/*.yaml；任何非法项都使加载失败（fail-closed）。</summary>
public static partial class P4BManifestLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private static readonly HashSet<string> Hives = new(StringComparer.OrdinalIgnoreCase)
    {
        "HKLM", "HKCU", "HKU", "HKCR"
    };

    private static readonly HashSet<string> RegistryTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "REG_SZ", "REG_EXPAND_SZ", "REG_DWORD", "REG_QWORD"
    };

    private static readonly HashSet<string> Startups = new(StringComparer.OrdinalIgnoreCase)
    {
        "automatic", "manual", "disabled"
    };

    private static readonly HashSet<string> AuditValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "none", "success", "failure", "success-failure"
    };

    private static readonly HashSet<string> PowerSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "balanced", "high-performance", "power-saver"
    };

    private static readonly HashSet<string> HibernateModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "on", "off", "keep"
    };

    private static readonly HashSet<string> PowerTimeouts = new(StringComparer.OrdinalIgnoreCase)
    {
        "standby-ac", "standby-dc", "hibernate-ac", "hibernate-dc", "monitor-ac", "monitor-dc"
    };

    private static readonly HashSet<string> FeatureStates = new(StringComparer.OrdinalIgnoreCase)
    {
        "enabled", "disabled"
    };

    private static readonly HashSet<string> SourceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "local", "smb", "http"
    };

    private static readonly HashSet<string> InstallerKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "msi", "exe"
    };

    private static readonly HashSet<string> VerifyKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "fileExists", "fileVersion", "msiProductCode", "registryValue", "serviceExists"
    };

    private static readonly HashSet<string> WuModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "disabled", "check", "download", "install"
    };

    /// <summary>加载清单目录。</summary>
    /// <param name="rootDirectory">manifests/p4b 目录。</param>
    /// <returns>已校验清单集合。</returns>
    public static P4BManifestSet Load(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        var root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(root))
        {
            throw new P4BManifestException(root, "清单目录不存在。");
        }

        var profiles = LoadFile<P4BProfileSet>(root, "profiles.yaml", "p4b.profiles");
        ValidateProfiles(profiles, "profiles.yaml");

        var security = LoadFile<SecurityBaselineManifest>(root, "security-baseline.yaml", "p4b.security-baseline");
        ValidateSecurity(security, "security-baseline.yaml");

        var region = LoadFile<RegionManifest>(root, "region.yaml", "p4b.region");
        ValidateRegion(region, "region.yaml");

        var time = LoadFile<TimeManifest>(root, "time.yaml", "p4b.time");
        ValidateTime(time, "time.yaml");

        var w32 = LoadFile<W32TimeManifest>(root, "w32time.yaml", "p4b.w32time");
        ValidateW32Time(w32, "w32time.yaml");

        var privacy = LoadFile<PrivacyManifest>(root, "privacy.yaml", "p4b.privacy");
        ValidatePolicyRegistry(privacy.RegistryValues, "privacy.yaml", "registryValues");
        ValidatePolicyServices(privacy.Services, "privacy.yaml", "services");

        var shell = LoadFile<ShellLayoutManifest>(root, "shell-layout.yaml", "p4b.shell-layout");
        ValidateShell(shell, root, "shell-layout.yaml");

        var apps = LoadFile<DefaultAppsManifest>(root, "default-apps.yaml", "p4b.default-apps");
        ValidateDefaultApps(apps, root, "default-apps.yaml");

        var power = LoadFile<PowerManifest>(root, "power.yaml", "p4b.power");
        ValidatePower(power, "power.yaml");

        var wu = LoadFile<WindowsUpdateManifest>(root, "windows-update.yaml", "p4b.windows-update");
        ValidateWindowsUpdate(wu, "windows-update.yaml");

        var features = LoadFile<FeaturesManifest>(root, "features.yaml", "p4b.features");
        ValidateFeatures(features, "features.yaml");

        var software = LoadFile<SoftwareManifest>(root, "software.yaml", "p4b.software");
        ValidateSoftware(software, "software.yaml");

        var drivers = LoadFile<DriversManifest>(root, "drivers.yaml", "p4b.drivers");
        ValidateDrivers(drivers, "drivers.yaml");

        var oem = LoadFile<OemManifest>(root, "oem.yaml", "p4b.oem");
        ValidateOem(oem, "oem.yaml");

        return new P4BManifestSet
        {
            RootDirectory = root,
            Profiles = profiles,
            SecurityBaseline = security,
            Region = region,
            Time = time,
            W32Time = w32,
            Privacy = privacy,
            ShellLayout = shell,
            DefaultApps = apps,
            Power = power,
            WindowsUpdate = wu,
            Features = features,
            Software = software,
            Drivers = drivers,
            Oem = oem
        };
    }

    private static T LoadFile<T>(string root, string fileName, string expectedKind)
        where T : class
    {
        var path = Path.Combine(root, fileName);
        if (!File.Exists(path))
        {
            throw new P4BManifestException(fileName, "必需清单文件缺失。");
        }

        T? value;
        try
        {
            using var reader = File.OpenText(path);
            value = Deserializer.Deserialize<T>(reader);
        }
        catch (YamlException exception)
        {
            throw new P4BManifestException(
                fileName,
                string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (value is null)
        {
            throw new P4BManifestException(fileName, "清单内容为空。");
        }

        var kind = (string?)value.GetType().GetProperty("Kind")?.GetValue(value);
        var schemaVersion = (int?)value.GetType().GetProperty("SchemaVersion")?.GetValue(value);
        Require(schemaVersion == 1, fileName, "schemaVersion 必须为 1。");
        Require(string.Equals(kind, expectedKind, StringComparison.Ordinal), fileName, "kind 必须为 " + expectedKind);
        return value;
    }

    private static void ValidateProfiles(P4BProfileSet set, string file)
    {
        Require(set.Profiles.Count > 0, file, "profiles 不能为空。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in set.Profiles)
        {
            Require(IsId(profile.Id), file, "profile id 非法：" + profile.Id);
            Require(ids.Add(profile.Id!), file, "profile id 重复：" + profile.Id);
            Require(!string.IsNullOrWhiteSpace(profile.DisplayName), file, "profile displayName 不能为空：" + profile.Id);
            Require(profile.Steps.Count > 0, file, "profile steps 不能为空：" + profile.Id);
            var stepIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var step in profile.Steps)
            {
                Require(StepIdRegex().IsMatch(step), file, "步骤标识非法：" + step);
                Require(stepIds.Add(step), file, "步骤重复：" + step);
            }
        }
    }

    private static void ValidateSecurity(SecurityBaselineManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: true);
        var access = manifest.SystemAccess;
        Require(access is not null, file, "systemAccess 不能为空。");
        Require(access!.MinimumPasswordLength is >= 0 and <= 128, file, "minimumPasswordLength 必须在 0-128。");
        Require(access.MaximumPasswordAge is null or (>= 0 and <= 999), file, "maximumPasswordAge 非法。");
        Require(access.LockoutBadCount is null or (>= 0 and <= 999), file, "lockoutBadCount 非法。");
        Require(access.LockoutDuration is null or (>= 0 and <= 99999), file, "lockoutDuration 非法。");
        Require(access.ResetLockoutCount is null or (>= 0 and <= 99999), file, "resetLockoutCount 非法。");
        if (manifest.Audit is { } audit)
        {
            Require(audit.Logon is null || AuditValues.Contains(audit.Logon), file, "audit.logon 非法。");
            Require(audit.AccountLogon is null || AuditValues.Contains(audit.AccountLogon), file, "audit.accountLogon 非法。");
        }

        foreach (var item in manifest.RegistryValues)
        {
            Require(IsId(item.Id), file, "registryValues id 非法：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Path) && !item.Path.StartsWith('\\'), file, "registryValues path 非法：" + item.Id);
            Require(item.Type is >= 1 and <= 7, file, "registryValues type 非法：" + item.Id);
            Require(item.Value is not null, file, "registryValues value 不能为空：" + item.Id);
        }

        foreach (var item in manifest.PrivilegeRights)
        {
            Require(IsId(item.Id), file, "privilegeRights id 非法：" + item.Id);
            Require(item.Name is not null && item.Name.StartsWith("Se", StringComparison.Ordinal), file, "privilegeRights name 非法：" + item.Id);
        }

        foreach (var item in manifest.Services)
        {
            Require(IsId(item.Id), file, "services id 非法：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Name), file, "services name 不能为空：" + item.Id);
            Require(item.Startup is not null && Startups.Contains(item.Startup), file, "services startup 非法：" + item.Id);
        }
    }

    private static void ValidateRegion(RegionManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: false);
        Require(!string.IsNullOrWhiteSpace(manifest.SystemLocale), file, "systemLocale 不能为空。");
        Require(manifest.HomeLocation is >= 0, file, "homeLocation 必须为非负整数。");
    }

    private static void ValidateTime(TimeManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: false);
        Require(!string.IsNullOrWhiteSpace(manifest.Timezone), file, "timezone 不能为空。");
    }

    private static void ValidateW32Time(W32TimeManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: false);
        Require(manifest.ServiceStartup is not null && Startups.Contains(manifest.ServiceStartup), file, "serviceStartup 非法。");
        if (manifest.Ntp is { } ntp)
        {
            foreach (var peer in ntp.Peers)
            {
                Require(!string.IsNullOrWhiteSpace(peer) && !peer.Contains(' ', StringComparison.Ordinal), file, "NTP 对端非法：" + peer);
            }
        }
    }

    private static void ValidatePolicyRegistry(List<PolicyRegistryItem> items, string file, string section)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            Require(IsId(item.Id), file, section + " id 非法：" + item.Id);
            Require(ids.Add(item.Id!), file, section + " id 重复：" + item.Id);
            Require(item.Hive is not null && Hives.Contains(item.Hive), file, section + " hive 非法：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Key) && !item.Key.StartsWith('\\') && !item.Key.Contains("..", StringComparison.Ordinal), file, section + " key 非法：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Name), file, section + " name 不能为空：" + item.Id);
            Require(item.Type is not null && RegistryTypes.Contains(item.Type), file, section + " type 非法：" + item.Id);
            Require(item.Value is not null, file, section + " value 不能为空：" + item.Id);
            if (item.Type is not null && (item.Type.Equals("REG_DWORD", StringComparison.OrdinalIgnoreCase) || item.Type.Equals("REG_QWORD", StringComparison.OrdinalIgnoreCase)))
            {
                Require(TryParseNumeric(item.Value!), file, section + " value 必须为数值：" + item.Id);
            }
        }
    }

    private static void ValidatePolicyServices(List<PolicyServiceItem> items, string file, string section)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            Require(IsId(item.Id), file, section + " id 非法：" + item.Id);
            Require(ids.Add(item.Id!), file, section + " id 重复：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Name), file, section + " name 不能为空：" + item.Id);
            Require(item.Startup is not null && Startups.Contains(item.Startup), file, section + " startup 非法：" + item.Id);
        }
    }

    private static void ValidateShell(ShellLayoutManifest manifest, string root, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: false);
        var start = manifest.StartLayout;
        Require(start is not null, file, "startLayout 不能为空。");
        Require(!string.IsNullOrWhiteSpace(start!.Win10Xml), file, "startLayout.win10Xml 不能为空。");
        manifest.Win10XmlAsset = LoadAsset(root, start.Win10Xml!, file);
        if (!string.IsNullOrWhiteSpace(start.Win11Json))
        {
            manifest.Win11JsonAsset = LoadAsset(root, start.Win11Json!, file);
        }

        if (manifest.TaskbarLayout is { Win10Xml: { Length: > 0 } taskbarXml })
        {
            _ = LoadAsset(root, taskbarXml, file);
        }
    }

    private static void ValidateDefaultApps(DefaultAppsManifest manifest, string root, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: false);
        Require(!string.IsNullOrWhiteSpace(manifest.XmlFile), file, "xmlFile 不能为空。");
        manifest.XmlAsset = LoadAsset(root, manifest.XmlFile!, file);
    }

    private static void ValidatePower(PowerManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: false);
        Require(
            manifest.Scheme is not null && (PowerSchemes.Contains(manifest.Scheme) || Guid.TryParse(manifest.Scheme, out _)),
            file,
            "scheme 非法（balanced/high-performance/power-saver/GUID）。");
        Require(manifest.Hibernate is null || HibernateModes.Contains(manifest.Hibernate), file, "hibernate 非法（on/off/keep）。");
        var settings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Timeouts)
        {
            Require(item.Setting is not null && PowerTimeouts.Contains(item.Setting), file, "timeouts.setting 非法：" + item.Setting);
            Require(settings.Add(item.Setting!), file, "timeouts.setting 重复：" + item.Setting);
            Require(item.Seconds is >= 0 and <= 86400, file, "timeouts.seconds 非法：" + item.Setting);
        }
    }

    private static void ValidateWindowsUpdate(WindowsUpdateManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: false);
        ValidatePolicyRegistry(manifest.Policies, file, "policies");
        ValidatePolicyServices(manifest.Services, file, "services");
        if (manifest.ScanInstall is { } scan)
        {
            Require(scan.Mode is not null && WuModes.Contains(scan.Mode), file, "scanInstall.mode 非法。");
            Require(scan.MaxMinutes is null or (>= 5 and <= 1440), file, "scanInstall.maxMinutes 非法。");
        }
    }

    private static void ValidateFeatures(FeaturesManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: true);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Features)
        {
            Require(!string.IsNullOrWhiteSpace(item.Name), file, "features.name 不能为空。");
            Require(names.Add(item.Name!), file, "features.name 重复：" + item.Name);
            Require(item.State is not null && FeatureStates.Contains(item.State), file, "features.state 非法：" + item.Name);
        }
    }

    private static void ValidateSoftware(SoftwareManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: true);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in manifest.Packages)
        {
            Require(IsId(package.Id), file, "packages.id 非法：" + package.Id);
            Require(ids.Add(package.Id!), file, "packages.id 重复：" + package.Id);
            Require(!string.IsNullOrWhiteSpace(package.DisplayName), file, "packages.displayName 不能为空：" + package.Id);
            Require(package.Source is not null && package.Source.Type is not null && SourceTypes.Contains(package.Source.Type), file, "packages.source.type 非法：" + package.Id);
            if (package.Source!.Type!.Equals("http", StringComparison.OrdinalIgnoreCase))
            {
                Require(Uri.TryCreate(package.Source.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps, file, "http 来源必须为 HTTPS：" + package.Id);
            }
            else
            {
                Require(!string.IsNullOrWhiteSpace(package.Source.Path), file, "packages.source.path 不能为空：" + package.Id);
            }

            Require(package.Sha256 is not null && Sha256Regex().IsMatch(package.Sha256), file, "packages.sha256 必须为 64 位十六进制：" + package.Id);
            Require(package.Installer is not null && package.Installer.Kind is not null && InstallerKinds.Contains(package.Installer.Kind), file, "packages.installer.kind 非法：" + package.Id);
            Require(package.Installer!.SuccessExitCodes.Count > 0, file, "packages.installer.successExitCodes 不能为空：" + package.Id);
            Require(package.Verify is not null && package.Verify.Kind is not null && VerifyKinds.Contains(package.Verify.Kind), file, "packages.verify.kind 非法：" + package.Id);
            switch (package.Verify!.Kind!.ToLowerInvariant())
            {
                case "fileexists":
                case "fileversion":
                    Require(!string.IsNullOrWhiteSpace(package.Verify.Path), file, "verify.path 不能为空：" + package.Id);
                    break;
                case "msiproductcode":
                    Require(!string.IsNullOrWhiteSpace(package.Verify.Value), file, "verify.value 不能为空：" + package.Id);
                    break;
                case "registryvalue":
                    Require(!string.IsNullOrWhiteSpace(package.Verify.Key) && !string.IsNullOrWhiteSpace(package.Verify.Name), file, "verify.key/name 不能为空：" + package.Id);
                    break;
                default:
                    Require(!string.IsNullOrWhiteSpace(package.Verify.Value), file, "verify.value 不能为空：" + package.Id);
                    break;
            }
        }
    }

    private static void ValidateDrivers(DriversManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: true);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in manifest.Online)
        {
            Require(IsId(item.Id), file, "online.id 非法：" + item.Id);
            Require(ids.Add(item.Id!), file, "online.id 重复：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.InfPath), file, "online.infPath 不能为空：" + item.Id);
            Require(string.IsNullOrWhiteSpace(item.Sha256) || Sha256Regex().IsMatch(item.Sha256), file, "online.sha256 非法：" + item.Id);
        }

        if (manifest.Offline is { } offline)
        {
            Require(!string.IsNullOrWhiteSpace(offline.ImagePath), file, "offline.imagePath 不能为空。");
            foreach (var item in offline.Drivers)
            {
                Require(IsId(item.Id), file, "offline.id 非法：" + item.Id);
                Require(ids.Add(item.Id!), file, "offline.id 重复：" + item.Id);
                Require(!string.IsNullOrWhiteSpace(item.InfPath), file, "offline.infPath 不能为空：" + item.Id);
                Require(string.IsNullOrWhiteSpace(item.Sha256) || Sha256Regex().IsMatch(item.Sha256), file, "offline.sha256 非法：" + item.Id);
            }
        }
    }

    private static void ValidateOem(OemManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file, requireApproval: true);
        Require(manifest.Detection is not null && manifest.Detection.UninstallRoots.Count > 0, file, "detection.uninstallRoots 不能为空。");
        foreach (var root in manifest.Detection!.UninstallRoots)
        {
            Require(root.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase), file, "uninstallRoots 必须以 HKLM\\ 开头：" + root);
        }

        if (manifest.Uninstall is { } uninstall)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in uninstall.Allowlist)
            {
                Require(!string.IsNullOrWhiteSpace(item.DisplayName), file, "allowlist.displayName 不能为空。");
                Require(names.Add(item.DisplayName!), file, "allowlist.displayName 重复：" + item.DisplayName);
                Require(item.Match is null || item.Match.Equals("exact", StringComparison.OrdinalIgnoreCase), file, "allowlist.match 仅支持 exact：" + item.DisplayName);
            }
        }
    }

    private static void ValidateMetadata(P4BMetadata? metadata, string file, bool requireApproval)
    {
        Require(metadata is not null, file, "metadata 不能为空。");
        Require(IsId(metadata!.Id), file, "metadata.id 非法：" + metadata.Id);
        Require(!string.IsNullOrWhiteSpace(metadata.DisplayName), file, "metadata.displayName 不能为空。");
        if (requireApproval)
        {
            Require(metadata.RequiresApproval == true, file, "红线能力的 metadata.requiresApproval 必须为 true。");
        }
    }

    private static P4BAsset LoadAsset(string root, string relativePath, string file)
    {
        Require(
            !Path.IsPathRooted(relativePath) && !relativePath.Contains("..", StringComparison.Ordinal),
            file,
            "资产路径必须为不带 .. 的相对路径：" + relativePath);
        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        Require(fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase), file, "资产路径越界：" + relativePath);
        Require(File.Exists(fullPath), file, "资产文件不存在：" + relativePath);
        var bytes = File.ReadAllBytes(fullPath);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return new P4BAsset(relativePath.Replace('\\', '/'), Convert.ToBase64String(bytes), sha);
    }

    private static bool TryParseNumeric(string value)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return long.TryParse(value[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out _);
        }

        return long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _);
    }

    private static bool IsId(string? value)
        => value is not null && IdRegex().IsMatch(value);

    private static void Require(bool condition, string file, string message)
    {
        if (!condition)
        {
            throw new P4BManifestException(file, message);
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^(B\\d{2}-[a-z0-9-]+|RB-[a-z0-9-]+|B80-software)$")]
    private static partial Regex StepIdRegex();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Regex();
}
