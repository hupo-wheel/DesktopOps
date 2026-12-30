using System.Diagnostics;
using System.Runtime.InteropServices;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Cli.Commands;

/// <summary>CLI 侧 CNG 签发辅助：统一控制台父窗口句柄与信封结构/绑定/验签诊断。</summary>
internal static class BcdApprovalCli
{
    /// <summary>当前控制台窗口句柄（0 表示无父窗口）。</summary>
    public static nint ConsoleWindowHandle
    {
        get
        {
            try
            {
                return GetConsoleWindow();
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                return 0;
            }
        }
    }

    /// <summary>创建使用默认机器信任锚路径的 CNG 签发服务。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <returns>CNG 签发服务。</returns>
    public static CngBcdApprovalService CreateService(
        IProcessRunner runner,
        BcdApprovalProtectionMode mode = BcdApprovalProtectionMode.Interactive)
        => new(runner, DesktopOpsPaths.CreateDefault(), null, mode);

    /// <summary>当前会话是否具备可见交互桌面/控制台（CNG 高保护弹窗的前置条件）。</summary>
    /// <returns>具备交互桌面返回 true。</returns>
    public static bool IsInteractiveConsole()
        => IsInteractiveConsole(
            Console.IsInputRedirected,
            Console.IsOutputRedirected,
            Environment.UserInteractive,
            Process.GetCurrentProcess().SessionId);

    /// <summary>判定给定控制台/会话参数是否具备可见交互桌面（供运行时与单测复用）。</summary>
    /// <param name="inputRedirected">标准输入是否重定向。</param>
    /// <param name="outputRedirected">标准输出是否重定向。</param>
    /// <param name="userInteractive">是否为交互式用户进程。</param>
    /// <param name="sessionId">当前进程会话号（0 为服务会话）。</param>
    /// <returns>具备交互桌面返回 true。</returns>
    public static bool IsInteractiveConsole(
        bool inputRedirected,
        bool outputRedirected,
        bool userInteractive,
        int sessionId)
        => userInteractive && sessionId != 0 && !inputRedirected && !outputRedirected;

    /// <summary>校验信封结构与计划绑定（不验签、不检查时间）。</summary>
    /// <param name="token">信封文本。</param>
    /// <param name="context">计划上下文。</param>
    /// <returns>错误列表；为空表示通过。</returns>
    public static IReadOnlyList<string> ValidateEnvelopeBinding(string? token, BcdApprovalContext context)
    {
        var parse = BcdApprovalEnvelope.Parse(token);
        if (!parse.Valid)
        {
            return parse.Errors;
        }

        return BcdApprovalEnvelope.ValidateBinding(parse.Payload!, context);
    }

    /// <summary>用指定信任公钥完整验签。</summary>
    /// <param name="trustPublicKeyPath">信任公钥路径。</param>
    /// <param name="token">信封文本。</param>
    /// <param name="context">计划上下文。</param>
    /// <param name="nowUtc">当前时间（UTC）。</param>
    /// <returns>错误列表；为空表示通过。</returns>
    public static IReadOnlyList<string> VerifyWithTrustAnchor(
        string trustPublicKeyPath,
        string? token,
        BcdApprovalContext context,
        DateTimeOffset nowUtc)
    {
        var anchor = BcdTrustAnchorStore.Load(trustPublicKeyPath, out var trustError);
        if (anchor is null)
        {
            return [trustError ?? "信任公钥无效。"];
        }

        return anchor.Verify(token, context, nowUtc).Errors;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();
}
