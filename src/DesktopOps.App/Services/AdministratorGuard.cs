using System.Runtime.InteropServices;
using System.Security.Principal;

namespace DesktopOps.App.Services;

/// <summary>启动时确保进程以管理员令牌运行；非管理员时通过 UAC 重新拉起自身。</summary>
public static class AdministratorGuard
{
    private const int SwShowNormal = 1;

    /// <summary>确保当前进程为管理员；需要时以 runas 重启自身并退出当前进程。</summary>
    /// <returns>当前进程已是管理员时返回 true（否则不返回）。</returns>
    public static bool EnsureElevatedOrExit()
    {
        if (IsAdministrator())
        {
            return true;
        }

        var executable = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(executable) && TryRelaunchElevated(executable!, BuildArguments()))
        {
            Environment.Exit(0);
        }

        Environment.Exit(1);
        return false;
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string? BuildArguments()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length <= 1)
        {
            return null;
        }

        return string.Join(' ', args.Skip(1).Select(QuoteArgument));
    }

    private static string QuoteArgument(string argument)
        => argument.Length > 0 && !argument.Any(char.IsWhiteSpace)
            ? argument
            : "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static bool TryRelaunchElevated(string executable, string? arguments)
    {
        var info = new ShellExecuteInfo
        {
            Size = Marshal.SizeOf<ShellExecuteInfo>(),
            Verb = "runas",
            File = executable,
            Parameters = arguments,
            Show = SwShowNormal
        };
        return ShellExecuteEx(ref info);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Window;
        public string? Verb;
        public string? File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public IntPtr Instance;
        public IntPtr IdList;
        public string? Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr Icon;
        public IntPtr Process;
    }
}
