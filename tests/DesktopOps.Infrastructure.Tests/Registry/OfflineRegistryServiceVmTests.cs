using System.Security.Principal;
using DesktopOps.Core.Registry;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Registry;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Registry;

public sealed class OfflineRegistryServiceVmTests
{
    [Fact]
    [Trait("Category", "需虚拟机")]
    public async Task Injects_Into_Offline_Hive_When_Preconditions_Met()
    {
        // 前置条件：管理员权限 + DESKTOPOPS_VM_OFFLINE_WINDOWS 指向已挂载离线映像的 Windows 目录。
        var offlineWindows = Environment.GetEnvironmentVariable("DESKTOPOPS_VM_OFFLINE_WINDOWS");
        if (string.IsNullOrWhiteSpace(offlineWindows) || !IsElevated())
        {
            return;
        }

        var spec = new RegistryValueSpec(
            "vm-smoke",
            true,
            "VM smoke test",
            "Low",
            RegistryHives.Software,
            @"DesktopOpsSelfTest",
            "Smoke",
            RegistryValueTypes.RegSz,
            "1");
        var service = new OfflineRegistryService(new ProcessRunner());

        var result = await service.ApplyAsync(
            offlineWindows,
            [spec],
            new OfflineRegistryOptions(DryRun: false, AllowMutating: true));

        result.Executed.Should().BeTrue();
        result.Succeeded.Should().BeTrue(result.Message);
        result.Values.Should().ContainSingle();
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
