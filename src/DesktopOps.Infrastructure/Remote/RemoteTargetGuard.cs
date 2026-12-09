using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DesktopOps.Core.Remote;

namespace DesktopOps.Infrastructure.Remote;

/// <summary>远程目标守卫：拒绝空目标与指向本机的目标，防止远程命令落到开发机。</summary>
public static class RemoteTargetGuard
{
    private static readonly string[] LocalHostNames = ["localhost", ".", "127.0.0.1", "::1"];

    /// <summary>校验目标合法性；不合法时抛出异常。</summary>
    /// <param name="target">远程目标。</param>
    public static void EnsureExplicit(RemoteTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(target.Host))
        {
            throw new ArgumentException("远程目标不能为空；必须显式指定目标主机。", nameof(target));
        }

        if (target.Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "远程端口必须在 1-65535 之间。");
        }

        if (IsLocalTarget(target.Host))
        {
            throw new InvalidOperationException(
                $"拒绝执行：目标 '{target.Host}' 指向本机。远程命令必须显式指定非本机目标。");
        }
    }

    /// <summary>判断主机是否指向本机。</summary>
    /// <param name="host">主机名或 IP。</param>
    /// <returns>是否为本机。</returns>
    public static bool IsLocalTarget(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var normalized = host.Trim().TrimEnd('.');
        if (normalized.Length == 0)
        {
            return true;
        }

        foreach (var name in LocalHostNames)
        {
            if (string.Equals(normalized, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (string.Equals(normalized, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, Dns.GetHostName(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        IPAddress[] resolved;
        try
        {
            resolved = Dns.GetHostAddresses(normalized);
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (resolved.Length == 0)
        {
            return false;
        }

        var localAddresses = GetLocalAddresses();
        return resolved.Any(address => localAddresses.Contains(address));
    }

    private static HashSet<IPAddress> GetLocalAddresses()
    {
        var addresses = new HashSet<IPAddress> { IPAddress.Loopback, IPAddress.IPv6Loopback };
        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
            {
                addresses.Add(unicast.Address);
            }
        }

        return addresses;
    }
}
