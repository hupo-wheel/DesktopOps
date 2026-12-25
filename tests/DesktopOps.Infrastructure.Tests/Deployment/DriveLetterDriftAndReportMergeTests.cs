using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Drivers;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DriveLetterDriftAndReportMergeTests
{
    private static readonly JsonSerializerOptions CamelOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    [Fact]
    public void VolumePathLocator_Builds_Serial_And_Volume_Relative_Path()
    {
        var temp = Path.Combine(Path.GetTempPath(), "dops-loc-" + Guid.NewGuid().ToString("N")[..8]);
        var sub = Path.Combine(temp, "DesktopOpsDrivers", "oem1");
        Directory.CreateDirectory(sub);
        try
        {
            var locator = VolumePathLocator.TryCreate(sub);
            locator.Should().NotBeNull();
            locator!.LiteralPath.Should().Be(Path.GetFullPath(sub));
            locator.VolumeSerial.Should().MatchRegex("^[0-9A-F]{8}$");
            var root = Path.GetPathRoot(Path.GetFullPath(sub))!;
            locator.RelativePath.Should().Be(Path.GetRelativePath(root, Path.GetFullPath(sub)));
            locator.RelativePath.Should().NotContain(":").And.NotStartWith("\\");

            // 网络路径与空值不生成定位信息（回退字面路径）
            VolumePathLocator.TryCreate(@"\\server\share\dir").Should().BeNull();
            VolumePathLocator.TryCreate("").Should().BeNull();
            VolumePathLocator.TryCreate(null).Should().BeNull();
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void FirstLogon_Script_Resolves_Locators_And_Merges_Gpu_Runtime_Into_Decision_Report()
    {
        var node = new DeploymentDriverFirstLogon(
            [
                new DeferredDriverDirectory(@"D:\DesktopOpsDrivers\oem1", DriverFirstLogonKind.AudioCompanion, ["dts.inf"], "apo")
                {
                    Locator = new PathLocator(@"D:\DesktopOpsDrivers\oem1", "1A2B3C4D", @"DesktopOpsDrivers\oem1")
                }
            ],
            new GpuProtectionPlan(GpuVendor.Amd, "32.0.21045.35002", true, false, ["amd-graphics"], null))
        {
            DecisionReportLocator = new PathLocator(
                @"D:\DesktopOpsDrivers\driver-decision-report.json", "1A2B3C4D", @"DesktopOpsDrivers\driver-decision-report.json")
        };

        var script = FirstLogonScriptBuilder.BuildScript(false, null, new DeploymentCleanup([], null), "job", node);

        script.Should().Contain("function Resolve-DesktopOpsPath");
        script.Should().Contain("Win32_LogicalDisk");
        script.Should().Contain("Resolve-DesktopOpsPath -Literal 'D:\\DesktopOpsDrivers\\oem1' -Serial '1A2B3C4D' -Relative 'DesktopOpsDrivers\\oem1'");
        script.Should().Contain("'DirectoryNotFound'");
        script.Should().Contain("gpuProtectionRuntime");
        script.Should().Contain("driver-decision-report.json");
        script.Should().Contain("-Literal 'D:\\DesktopOpsDrivers\\driver-decision-report.json' -Serial '1A2B3C4D'");
        script.Should().NotContain("catch { }");
    }

    [Fact]
    public void Plan_Locator_Is_Omitted_When_Null_And_Preserved_When_Present()
    {
        var legacy = new DeploymentDriverFirstLogon(
            [new DeferredDriverDirectory(@"D:\drv", DriverFirstLogonKind.AudioCompanion, [], "x")],
            null);
        JsonSerializer.Serialize(legacy, CamelOptions).Should().NotContain("locator");

        var located = legacy with
        {
            DriverDirsFirstLogon =
            [
                legacy.DriverDirsFirstLogon[0] with
                {
                    Locator = new PathLocator(@"D:\drv", "1A2B3C4D", "drv")
                }
            ],
            DecisionReportLocator = new PathLocator(@"D:\report.json", "1A2B3C4D", "report.json")
        };
        var json = JsonSerializer.Serialize(located, CamelOptions);
        var round = JsonSerializer.Deserialize<DeploymentDriverFirstLogon>(json, CamelOptions)!;
        round.DriverDirsFirstLogon[0].Locator.Should().Be(new PathLocator(@"D:\drv", "1A2B3C4D", "drv"));
        round.DecisionReportLocator.Should().Be(new PathLocator(@"D:\report.json", "1A2B3C4D", "report.json"));
    }

    [Fact]
    public void Validator_Rejects_Malformed_Locators()
    {
        var baseline = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            JobId = "locator-validation",
            Base = new DesktopOps.Infrastructure.Pe.Guided.PeGuidedPlanInput
            {
                Mode = DesktopOps.Infrastructure.Pe.Guided.PeGuidedMode.Manual,
                DiskNumber = 0,
                WindowsPartitionNumber = 2,
                WindowsPartitionSizeBytes = 32L * 1024 * 1024 * 1024,
                InstallIndex = 1
            }
        });

        var bad = baseline with
        {
            DriverFirstLogon = new DeploymentDriverFirstLogon(
                [
                    new DeferredDriverDirectory(@"D:\drv", DriverFirstLogonKind.AudioCompanion, ["a.inf"], "x")
                    {
                        Locator = new PathLocator(@"D:\drv", "ZZ", @"..\escape")
                    }
                ],
                null)
            {
                DecisionReportLocator = new PathLocator(@"D:\r.json", "1A2B3C4D", @"D:\absolute\bad.json")
            }
        };
        bad = DeploymentPlanHasher.WithComputedHash(bad);
        var errors = DeploymentPlanValidator.Validate(bad);
        errors.Should().Contain(e => e.Contains("volumeSerial"));
        errors.Should().Contain(e => e.Contains("relativePath") && e.Contains(".."));
        errors.Should().Contain(e => e.Contains("decisionReportLocator") && e.Contains("相对路径"));

        var good = DeploymentPlanHasher.WithComputedHash(baseline with
        {
            DriverFirstLogon = new DeploymentDriverFirstLogon(
                [
                    new DeferredDriverDirectory(@"D:\drv", DriverFirstLogonKind.AudioCompanion, ["a.inf"], "x")
                    {
                        Locator = new PathLocator(@"D:\drv", "1A2B3C4D", @"DesktopOpsDrivers\drv")
                    }
                ],
                null)
            {
                DecisionReportLocator = new PathLocator(@"D:\DesktopOpsDrivers\driver-decision-report.json", "1A2B3C4D", @"DesktopOpsDrivers\driver-decision-report.json")
            }
        });
        DeploymentPlanValidator.Validate(good).Should().BeEmpty();
    }

    [Fact]
    public async Task Decision_Report_RoundTrips_Gpu_Protection_Runtime()
    {
        using var temp = new TempDir();
        var report = new DriverDecisionReport(
            DriverDecisionReport.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            false,
            false,
            false,
            [],
            new GpuProtectionPlan(GpuVendor.Amd, "32.0.21045.35002", true, false, ["amd-graphics"], null))
        {
            GpuProtectionRuntime = new GpuProtectionRuntimeResult(
                true,
                "32.0.21045.35002",
                1,
                ["update-1"],
                "registry-global",
                "present",
                null,
                DateTimeOffset.UtcNow,
                "gpu-protection-result.json")
        };
        await DriverDecisionReportStore.SaveAsync(temp.Path, report);
        var json = File.ReadAllText(Path.Combine(temp.Path, DriverDecisionReportStore.FileName));
        json.Should().Contain("gpuProtectionRuntime").And.Contain("hiddenUpdateCount").And.Contain("companionApp");

        var loaded = DriverDecisionReportStore.Load(temp.Path)!;
        loaded.GpuProtectionRuntime.Should().NotBeNull();
        loaded.GpuProtectionRuntime!.InstallVerified.Should().BeTrue();
        loaded.GpuProtectionRuntime.HiddenUpdateCount.Should().Be(1);
        loaded.GpuProtectionRuntime.HiddenUpdateIds.Should().Equal("update-1");
        loaded.GpuProtectionRuntime.FallbackUsed.Should().Be("registry-global");
        loaded.GpuProtectionRuntime.CompanionApp.Should().Be("present");
        loaded.GpuProtection!.ExpectedDriverVersion.Should().Be("32.0.21045.35002");

        // 静态计划报告（无运行时块）序列化不含 gpuProtectionRuntime，向后兼容
        var staticJson = JsonSerializer.Serialize(report with { GpuProtectionRuntime = null }, CamelOptions);
        staticJson.Should().NotContain("gpuProtectionRuntime");
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dops-rt-" + Guid.NewGuid().ToString("N")[..8]);

        public TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
