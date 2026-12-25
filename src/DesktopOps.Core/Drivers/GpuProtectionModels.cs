using System.Text.Json.Serialization;

namespace DesktopOps.Core.Drivers;

/// <summary>受保护的显卡厂商（仅 AMD / NVIDIA；Intel 核显不在本节保护范围）。</summary>
public enum GpuVendor
{
    /// <summary>无（核显/无独显）。</summary>
    None,

    /// <summary>AMD（VEN_1002）。</summary>
    Amd,

    /// <summary>NVIDIA（VEN_10DE）。</summary>
    Nvidia
}

/// <summary>旧系统探测到的一块 Display 设备（用于保护资格判定）。</summary>
public sealed record GpuDeviceInfo(
    string Name,
    string HardwareId,
    string Provider,
    string DriverVersion);

/// <summary>写入 deploy-plan.json 的显卡保护计划（供首登 G1/G2/G3 使用）。</summary>
public sealed record GpuProtectionPlan(
    GpuVendor Vendor,
    string? ExpectedDriverVersion,
    bool OptimizationSwitchOff,
    bool AllowGlobalFallback,
    IReadOnlyList<string> ExplicitHideRuleIds,
    string? SkippedReason);

/// <summary>显卡保护门禁纯逻辑（与首登脚本共享同一判定顺序语义）。</summary>
public static class GpuProtectionGate
{
    public const string ReasonVmDetected = "vm-detected";
    public const string ReasonSwitchOn = "switch-on";
    public const string ReasonNoGpu = "no-gpu";

    /// <summary>
    /// 虚拟显示设备判定：ROOT/SWD 枚举、虚拟机显卡 Vendor ID（VMware/VirtualBox/QEMU/virtio/Hyper-V/Xen）与
    /// 远程控制虚拟显示器（Oray/ToDesk/Parsec/IddCx 等）一律不参与显卡保护判定。
    /// </summary>
    public static bool IsVirtualDisplay(GpuDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var id = device.HardwareId ?? string.Empty;
        var name = device.Name ?? string.Empty;
        var provider = device.Provider ?? string.Empty;
        foreach (var token in VirtualHardwareTokens)
        {
            if (id.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return NameTokens.Any(token => name.Contains(token, StringComparison.OrdinalIgnoreCase))
            || NameTokens.Any(token => provider.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] VirtualHardwareTokens =
    [
        "ROOT\\", "SWD\\",
        "VEN_15AD", "VEN_80EE", "VEN_1234", "VEN_1AF4", "VEN_1414", "VEN_5853", "VEN_1B36"
    ];

    private static readonly string[] NameTokens =
    [
        "Oray", "ToDesk", "Parsec", "DeskView", "Virtual Display", "Virtual-Display", "IddCx",
        "Indirect Display", "Basic Display", "Basic Render", "Remote Display", "Standard VGA",
        "Hyper-V Video", "VMware SVGA", "VirtualBox Graphics", "VirtIO GPU", "QXL"
    ];

    /// <summary>从 Display 设备列表识别受保护显卡厂商；AMD 优先于 NVIDIA（多块显卡取首个受保护项），虚拟设备不计入。</summary>
    public static GpuVendor DetectProtectedVendor(IEnumerable<GpuDeviceInfo> displayDevices)
    {
        ArgumentNullException.ThrowIfNull(displayDevices);
        var found = GpuVendor.None;
        foreach (var device in displayDevices)
        {
            if (IsVirtualDisplay(device))
            {
                continue;
            }

            var id = device.HardwareId ?? string.Empty;
            if (id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
            {
                found = GpuVendor.Nvidia;
            }
            else if (id.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) && found == GpuVendor.None)
            {
                found = GpuVendor.Amd;
            }
        }

        return found;
    }

    /// <summary>取厂商匹配显卡的期望驱动版本（排除虚拟显示设备，避免误取 Oray 等虚拟显示器版本）。</summary>
    public static string? FindExpectedDriverVersion(GpuVendor vendor, IEnumerable<GpuDeviceInfo> displayDevices)
    {
        var token = vendor switch
        {
            GpuVendor.Amd => "VEN_1002",
            GpuVendor.Nvidia => "VEN_10DE",
            _ => null
        };
        if (token is null)
        {
            return null;
        }

        return displayDevices
            .Where(device => !IsVirtualDisplay(device))
            .FirstOrDefault(device =>
                (device.HardwareId ?? string.Empty).Contains(token, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(device.DriverVersion))
            ?.DriverVersion;
    }

    /// <summary>构建保护计划：9.1 三条件任一不满足即给出 SkippedReason，且计划内明确不写任何隐藏动作。</summary>
    public static GpuProtectionPlan BuildPlan(
        bool virtualMachine,
        IEnumerable<GpuDeviceInfo> displayDevices,
        bool optimizationSwitchOff,
        bool allowGlobalFallback,
        IReadOnlyList<string>? explicitHideRuleIds = null)
    {
        var devices = displayDevices as IList<GpuDeviceInfo> ?? displayDevices.ToList();
        var vendor = DetectProtectedVendor(devices);
        var expectedVersion = FindExpectedDriverVersion(vendor, devices);
        var skipped = virtualMachine
            ? ReasonVmDetected
            : !optimizationSwitchOff
                ? ReasonSwitchOn
                : vendor == GpuVendor.None
                    ? ReasonNoGpu
                    : null;

        return new GpuProtectionPlan(
            skipped is not null ? GpuVendor.None : vendor,
            expectedVersion,
            optimizationSwitchOff,
            allowGlobalFallback,
            explicitHideRuleIds ?? [],
            skipped);
    }

    /// <summary>
    /// 首登 G2 隐藏判定：wu-driver-filters 显式命中 → 直接隐藏；否则按 9.1（须已过 G1 验证且无 switch 跳过）。
    /// </summary>
    public static bool ShouldHideInFirstLogon(
        bool explicitFilterHit,
        bool respectOptimizationSwitch,
        bool optimizationSwitchOff,
        bool deviceStatusOk,
        bool versionMatched,
        GpuVendor planVendor,
        string updateDriverClass,
        string updateProviderOrTitle,
        string updateHardwareId,
        string vendorTokenForPlan)
    {
        if (!string.Equals(updateDriverClass, "Display", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!explicitFilterHit)
        {
            if (respectOptimizationSwitch && !optimizationSwitchOff)
            {
                return false;
            }

            return planVendor != GpuVendor.None
                && (deviceStatusOk && versionMatched)
                && (!string.IsNullOrWhiteSpace(vendorTokenForPlan)
                    && updateHardwareId.Contains(vendorTokenForPlan, StringComparison.OrdinalIgnoreCase));
        }

        if (respectOptimizationSwitch && !optimizationSwitchOff)
        {
            return false;
        }

        _ = updateProviderOrTitle;
        return true;
    }
}
