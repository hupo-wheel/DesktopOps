using System.Text;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>unattend.xml 生成器：specialize + oobeSystem 两 pass，写入 Panther。</summary>
public static class UnattendGenerator
{
    /// <summary>步骤编号。</summary>
    public const string StepId = "D12.unattend";

    /// <summary>生成 unattend.xml 内容（ComputerName=*、China Standard Time、WORKGROUP）。</summary>
    /// <returns>XML 文本。</returns>
    public static string BuildXml()
        => """
           <?xml version="1.0" encoding="utf-8"?>
           <unattend xmlns="urn:schemas-microsoft-com:unattend">
             <settings pass="specialize">
               <component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <Identification>
                   <JoinWorkgroup>WORKGROUP</JoinWorkgroup>
                 </Identification>
               </component>
               <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <ComputerName>*</ComputerName>
                 <TimeZone>China Standard Time</TimeZone>
               </component>
             </settings>
             <settings pass="oobeSystem">
               <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <OOBE>
                   <HideEULAPage>true</HideEULAPage>
                 </OOBE>
               </component>
             </settings>
           </unattend>
           """;

    /// <summary>写入 unattend.xml（dry-run 只渲染预览；提供 sourcePath 则复制其内容，缺省用内置默认 XML）。</summary>
    /// <param name="targetPath">目标路径（如 W:\Windows\Panther\unattend.xml）。</param>
    /// <param name="options">模式。</param>
    /// <param name="sourcePath">unattend 源文件路径（可选；缺省用内置默认 XML）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static async Task<StageStepResult> RunAsync(
        string targetPath,
        StageExecutionOptions options,
        string? sourcePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        var commandLine = sourcePath is null ? "写入 " + targetPath : "复制 " + sourcePath + " → " + targetPath;

        if (options.DryRun)
        {
            var preview = sourcePath is null ? BuildXml() : "复制 " + sourcePath + " 到 " + targetPath;
            return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Planned, null, null, preview);
        }

        try
        {
            var directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (sourcePath is not null)
            {
                if (!File.Exists(sourcePath))
                {
                    return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null, "unattend 源文件不存在：" + sourcePath);
                }

                File.Copy(sourcePath, targetPath, overwrite: true);
            }
            else
            {
                var xml = BuildXml();
                await File.WriteAllTextAsync(targetPath, xml, new UTF8Encoding(false), cancellationToken)
                    .ConfigureAwait(false);
            }

            return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Executed);
        }
        catch (IOException exception)
        {
            return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null, exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null, exception.Message);
        }
    }
}
