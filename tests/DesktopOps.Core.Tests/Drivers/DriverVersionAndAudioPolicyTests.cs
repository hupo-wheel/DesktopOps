using DesktopOps.Core.Drivers;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Drivers;

public sealed class DriverVersionAndAudioPolicyTests
{
    [Fact]
    public void Version_Compare_Normalizes_Prefix_And_NonEqual_Length()
    {
        DriverVersionComparer.CompareNormalized(
            new DriverVersionInfo("10.0.1234.5", null), new DriverVersionInfo("15.1234.5", null)).Should().Be(0);
        DriverVersionComparer.CompareNormalized(
            new DriverVersionInfo("10.0.1234.6", null), new DriverVersionInfo("15.1234.5", null)).Should().BePositive();
        DriverVersionComparer.CompareVersionText("1.2.3", "1.2.3.0").Should().Be(0);
        DriverVersionComparer.CompareVersionText("1.2.10.0", "1.2.9.99").Should().BePositive();
    }

    [Fact]
    public void Version_Compare_Uses_Date_Fallback_And_Does_Not_ReDownload_When_Equal()
    {
        DriverVersionComparer.IsNewerNormalized(
            new DriverVersionInfo("10.0.1.0", "2025-06-01"), new DriverVersionInfo("10.0.1.0", "2024-06-01")).Should().BeTrue();
        DriverVersionComparer.IsNewerNormalized(
            new DriverVersionInfo("10.0.1.0", "2024-06-01"), new DriverVersionInfo("10.0.1.0", "2025-06-01")).Should().BeFalse();
        DriverVersionComparer.CompareNormalized(
            new DriverVersionInfo("10.0.1.0", null), new DriverVersionInfo("15.1.0.0", null)).Should().Be(0);
    }

    [Fact]
    public void Audio_Classifier_Classifies_Function_Companion_And_Conservative_Default()
    {
        var classifier = CreateClassifier();
        classifier.ClassifyPackage("hdxrt.inf", "Realtek Semiconductor Corp.", "MEDIA", ["HDAUDIO\\FUNC_01"], ["hdxrt.inf", "RTKVHD64.sys"])
            .Kind.Should().Be(AudioComponentKind.AudioFunction);
        classifier.ClassifyPackage("dtsapo4ultraasusextensionpkg.inf", "DTS", "MEDIA", ["SWD\\DTS"], ["a.inf"])
            .Kind.Should().Be(AudioComponentKind.AudioCompanion);
        classifier.ClassifyPackage("a-volutenh3aposwc.inf", "A-Volute", "MEDIA", ["SWD\\APO"], ["NAHIMICV3apo.dll", "NahimicService.exe"])
            .Kind.Should().Be(AudioComponentKind.AudioCompanion);
        classifier.ClassifyPackage("realtekusbapo.inf", "Realtek", "MEDIA", ["USB\\VID_0BDA"], ["RtkMicUUn64.dll"])
            .Kind.Should().Be(AudioComponentKind.AudioCompanion);
        classifier.ClassifyPackage("mysteryaudio.inf", "OEM", "MEDIA", ["HDAUDIO\\FUNC_X"], ["unknown.sys"])
            .Kind.Should().Be(AudioComponentKind.AudioCompanion, "归属不明的音频驱动必须保守延后");
        classifier.ClassifyPackage("e1d.inf", "Intel", "Net", ["PCI\\VEN_8086&DEV_15F3"], ["e1d.sys"])
            .Kind.Should().Be(AudioComponentKind.NotAudio);
        // 同时承载功能驱动与伴侣文件特征：整包判 AudioCompanion
        classifier.ClassifyPackage("hdxrt.inf", "Realtek", "MEDIA", ["HDAUDIO\\FUNC_01"], ["hdxrt.inf", "NAHIMICV3apo.dll"])
            .Kind.Should().Be(AudioComponentKind.AudioCompanion);
    }

    [Fact]
    public void Audio_Directory_Without_SplitVerified_Stays_Deferred()
    {
        var dir = Directory.CreateTempSubdirectory("dops-aud-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "hdxrt.inf"), "Provider = %Realtek%");
            File.WriteAllText(Path.Combine(dir, "dtsapo.inf"), "Provider = %DTS%");
            var result = CreateClassifier().ClassifyDirectory(dir);
            result.Kind.Should().Be(AudioComponentKind.AudioCompanion);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Gpu_Detection_And_Protection_Gates()
    {
        GpuProtectionGate.DetectProtectedVendor([new GpuDeviceInfo("AMD Radeon", "PCI\\VEN_1002&DEV_744C", "AMD", "31.0.1.1")]).Should().Be(GpuVendor.Amd);
        GpuProtectionGate.DetectProtectedVendor([new GpuDeviceInfo("NVIDIA RTX", "PCI\\VEN_10DE&DEV_2684", "NVIDIA", "32.0.15.1")]).Should().Be(GpuVendor.Nvidia);
        GpuProtectionGate.DetectProtectedVendor([new GpuDeviceInfo("Intel Iris Xe", "PCI\\VEN_8086&DEV_46A6", "Intel", "31.0.101.1")]).Should().Be(GpuVendor.None);
        GpuProtectionGate.DetectProtectedVendor([]).Should().Be(GpuVendor.None);

        // 虚拟显示设备（VMware SVGA / Hyper-V / Basic Display / Oray 虚拟显示器）不参与显卡保护，也不得作为期望版本来源
        GpuProtectionGate.DetectProtectedVendor([
            new GpuDeviceInfo("OrayIddDriver Device", "ROOT\\DISPLAY\\0001", "Oray", "17.50.19.949"),
            new GpuDeviceInfo("VMware SVGA 3D", "PCI\\VEN_15AD&DEV_0405", "VMware", "2.0"),
            new GpuDeviceInfo("Microsoft Basic Display Adapter", "ROOT\\BASICDISPLAY", "Microsoft", "10.0")
        ]).Should().Be(GpuVendor.None);
        var amdPlan = GpuProtectionGate.BuildPlan(false, [
            new GpuDeviceInfo("OrayIddDriver Device", "ROOT\\DISPLAY\\0001", "Oray", "17.50.19.949"),
            new GpuDeviceInfo("AMD Radeon RX 6750 XT", "PCI\\VEN_1002&DEV_73DF", "AMD", "32.0.21045.35002")
        ], true, false);
        amdPlan.Vendor.Should().Be(GpuVendor.Amd);
        amdPlan.ExpectedDriverVersion.Should().Be("32.0.21045.35002");
        amdPlan.SkippedReason.Should().BeNull();

        var vmPlan = GpuProtectionGate.BuildPlan(true, [new GpuDeviceInfo("AMD", "PCI\\VEN_1002&DEV_1", "AMD", "1.0")], true, false);
        vmPlan.SkippedReason.Should().Be(GpuProtectionGate.ReasonVmDetected);
        vmPlan.Vendor.Should().Be(GpuVendor.None);

        var switchOnPlan = GpuProtectionGate.BuildPlan(false, [new GpuDeviceInfo("AMD", "PCI\\VEN_1002&DEV_1", "AMD", "1.0")], false, false);
        switchOnPlan.SkippedReason.Should().Be(GpuProtectionGate.ReasonSwitchOn);

        // switch 已勾选：不隐藏任何更新
        GpuProtectionGate.ShouldHideInFirstLogon(true, true, false, true, true, GpuVendor.Amd, "Display", "AMD", "PCI\\VEN_1002", "VEN_1002")
            .Should().BeFalse();
        GpuProtectionGate.ShouldHideInFirstLogon(false, true, false, true, true, GpuVendor.Amd, "Display", "AMD", "PCI\\VEN_1002", "VEN_1002")
            .Should().BeFalse();
        // install unverified：不执行隐藏
        GpuProtectionGate.ShouldHideInFirstLogon(false, true, true, false, true, GpuVendor.Nvidia, "Display", "NVIDIA", "PCI\\VEN_10DE", "VEN_10DE")
            .Should().BeFalse();
        GpuProtectionGate.ShouldHideInFirstLogon(false, true, true, true, false, GpuVendor.Nvidia, "Display", "NVIDIA", "PCI\\VEN_10DE", "VEN_10DE")
            .Should().BeFalse();
        // 验证通过且非 Display 类不受影响
        GpuProtectionGate.ShouldHideInFirstLogon(false, true, true, true, true, GpuVendor.Nvidia, "Display", "NVIDIA", "PCI\\VEN_10DE", "VEN_10DE")
            .Should().BeTrue();
        GpuProtectionGate.ShouldHideInFirstLogon(true, true, true, true, true, GpuVendor.Amd, "Net", "Intel", "PCI\\VEN_8086", "VEN_1002")
            .Should().BeFalse();
    }

    private static AudioComponentClassifier CreateClassifier()
        => new(new AudioCompanionManifest(
            ["MEDIA", "{4d36e96c-e325-11ce-bfc1-08002be10318}"],
            ["HDAUDIO\\", "UAI\\"],
            [
                new AudioCompanionRule("rtk-fn", "function", ["hdxrt"], [], [], [], false, null),
                new AudioCompanionRule("apo", "companion", ["apo"], [], [], ["NAHIMICV3apo.dll"], false, null),
                new AudioCompanionRule("dts", "companion", ["dtsapo"], ["DTS"], [], ["DTSAPO"], false, null)
            ],
            "mixed-or-unknown"));
}
