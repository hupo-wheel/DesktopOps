namespace DesktopOps.Infrastructure.Deployment;

/// <summary>首登自清理默认动作：删除 unattend 敏感残留与首登脚本本身。</summary>
public static class DeploymentCleanupDefaults
{
    /// <summary>首登脚本结果目录（新系统内；相对路径的基准目录）。</summary>
    public const string ResultDirectory = @"C:\ProgramData\DesktopOps";

    /// <summary>构造默认自清理清单（全部 IgnoreErrors=true，清理不阻断主流程）。</summary>
    /// <returns>v2 计划 Cleanup 节点。</returns>
    public static DeploymentCleanup CreateDefault()
        => new(
            [
                new DeploymentCleanupAction(
                    "delete-unattend",
                    DeploymentCleanupActionKind.DeleteFile,
                    @"C:\Windows\Panther\unattend.xml",
                    true),
                new DeploymentCleanupAction(
                    "delete-unattend-dir",
                    DeploymentCleanupActionKind.DeleteDir,
                    @"C:\Windows\Panther\unattend",
                    true),
                new DeploymentCleanupAction(
                    "delete-firstlogon-script",
                    DeploymentCleanupActionKind.DeleteFile,
                    FirstLogonScriptBuilder.InOsScriptPath,
                    true)
            ],
            FirstLogonScriptBuilder.CleanupReportFileName);
}
