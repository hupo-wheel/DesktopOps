using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using DesktopOps.Core.SelfCheck;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.SelfCheck;

/// <summary>采集 Windows 本机启动自检事实。</summary>
public sealed class WindowsSelfCheckProbe : ISelfCheckProbe
{
    /// <inheritdoc />
    public Task<SystemCheckFacts> CollectAsync(
        SelfCheckOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var cacheDirectory = Path.GetFullPath(options.CacheDirectory);
        var logDirectory = Path.GetFullPath(options.LogDirectory);
        var osBuild = TryGetOsBuild();
        var cacheWritable = TryEnsureWritable(cacheDirectory);
        var logWritable = TryEnsureWritable(logDirectory);

        var facts = new SystemCheckFacts(
            OsBuild: osBuild,
            OsDescription: RuntimeInformation.OSDescription,
            Is64BitOperatingSystem: Environment.Is64BitOperatingSystem,
            IsElevated: IsElevated(),
            IsDismPresent: File.Exists(Path.Combine(Environment.SystemDirectory, "dism.exe")),
            DotNetMajorVersion: Environment.Version.Major,
            CacheDriveFreeBytes: TryGetFreeBytes(cacheDirectory),
            CacheDirectoryWritable: cacheWritable,
            LogDirectoryWritable: logWritable,
            OperationalNetworkAdapters: CountOperationalNetworkAdapters(),
            CacheDirectory: cacheDirectory,
            LogDirectory: logDirectory);

        return Task.FromResult(facts);
    }

    private static int TryGetOsBuild()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key?.GetValue("CurrentBuildNumber") is string buildText
                && int.TryParse(buildText, NumberStyles.None, CultureInfo.InvariantCulture, out var build))
            {
                return build;
            }
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or SecurityException)
        {
        }

        return Environment.OSVersion.Version.Build;
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception exception) when (
            exception is SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryEnsureWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probePath = Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}");
            using var stream = new FileStream(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);
            stream.WriteByte(0);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or SecurityException)
        {
            return false;
        }
    }

    private static long TryGetFreeBytes(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(directory);
            if (string.IsNullOrWhiteSpace(root))
            {
                return 0;
            }

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or SecurityException)
        {
            return 0;
        }
    }

    private static int CountOperationalNetworkAdapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Count(
                item => item.OperationalStatus == OperationalStatus.Up
                    && item.NetworkInterfaceType != NetworkInterfaceType.Loopback);
        }
        catch (NetworkInformationException)
        {
            return 0;
        }
    }
}
