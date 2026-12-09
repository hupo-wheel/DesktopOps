namespace DesktopOps.Infrastructure.Tests.Dism;

internal static class SampleWimOutput
{
    public const string TwoImages = """
        Deployment Image Servicing and Management tool
        Version: 10.0.26100.1

        Details for image : C:\Images\install.wim

        Index : 1
        Name : Windows 11 Pro
        Description : Windows 11 Pro
        Size : 4,000,000,000 bytes
        WIM Bootable : No
        Architecture : x64
        Version : 10.0.26100
        Edition : Professional
        Languages :
            en-US (Default)
            zh-CN

        Index : 2
        Name : Windows 11 Enterprise
        Description : Windows 11 Enterprise : volume license
        Size : 5,000,000,000 bytes
        WIM Bootable : Yes
        Architecture : arm64
        Version : 10.0.26100
        Edition : Enterprise
        Languages :
            en-US (Default)
        """;
}
