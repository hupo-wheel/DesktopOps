using System.Text;
using System.Xml;
using System.Xml.Linq;
using DesktopOps.Core.Drivers;
using DesktopOps.Core.Unattend;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>D12 unattend 写入请求（可选注入首登任务：证据标记 + 自清理）。</summary>
public sealed record UnattendWriteRequest
{
    /// <summary>目标路径（如 W:\Windows\Panther\unattend.xml）。</summary>
    public required string TargetPath { get; init; }

    /// <summary>unattend 源文件路径（可选；缺省用内置默认 XML）。</summary>
    public string? SourcePath { get; init; }

    /// <summary>unattend 源内容（优先于 SourcePath；用于部署前预读，避免格式化后源文件被删除）。</summary>
    public string? SourceContent { get; init; }

    /// <summary>是否写入首次登录证据标记。</summary>
    public bool EmitFirstBootEvidence { get; init; }

    /// <summary>证据共享 UNC（可选；空则仅写新系统本地证据文件）。</summary>
    public string? EvidenceShareUnc { get; init; }

    /// <summary>首登自清理动作清单（可选；v2 计划 Cleanup 节点）。</summary>
    public DeploymentCleanup? Cleanup { get; init; }

    /// <summary>首登延后驱动与显卡保护节点（可选；v2 计划 DriverFirstLogon 节点）。</summary>
    public DeploymentDriverFirstLogon? FirstLogonDrivers { get; init; }

    /// <summary>首登脚本在部署盘的写入路径（如 W:\Windows\Temp\desktopops-firstlogon.ps1；需要首登任务时必填）。</summary>
    public string? FirstLogonScriptPath { get; init; }

    /// <summary>外置首登脚本文件（unattend FirstLogonCommands 引用的脚本，如写入 W:\Windows\Setup\Scripts\DesktopOps）。</summary>
    public IReadOnlyList<FirstLogonScriptFile> FirstLogonScripts { get; init; } = [];

    /// <summary>外置首登脚本的落盘目录（目标系统 Windows\Setup\Scripts\DesktopOps 在部署盘的对应路径）。</summary>
    public string? ScriptsDirectory { get; init; }

    /// <summary>是否启用部署后自动安装（specialize 注册首登一次性任务 DesktopOpsPostDeploy）。</summary>
    public bool PostDeployEnabled { get; init; }

    /// <summary>部署盘上写入首登任务 XML 的路径（如 W:\Windows\Setup\Scripts\DesktopOps\desktopops-postdeploy.xml）。</summary>
    public string? PostDeployTaskXmlPath { get; init; }

    /// <summary>空密码账户首登免改密脚本（SetupComplete.cmd）的落盘路径；未提供时按 TargetPath 所在 Windows 目录推导。</summary>
    public string? SetupCompleteScriptPath { get; init; }

    /// <summary>作业标识（写入清理报告，可选）。</summary>
    public string? JobId { get; init; }
}

/// <summary>unattend.xml 生成器：写入 Panther，并可注入首登系统任务（证据标记 + 自清理）。</summary>
public static class UnattendGenerator
{
    /// <summary>步骤编号。</summary>
    public const string StepId = "D12.unattend";

    private const string FirstLogonPlaceholder = "<!--FirstBootEvidence-->";

    /// <summary>SetupComplete.cmd 中 DesktopOps 块的幂等标记。</summary>
    private const string SetupCompleteMarker = "rem DesktopOpsSetupComplete";

    /// <summary>目标系统内的应用安装目录（固定 C: 系统盘）。</summary>
    private const string InOsInstalledAppDirectory = @"C:\Program Files\" + PostDeployConstants.InstalledDirectoryName;

    /// <summary>目标系统内的任务计划 XML 命名空间。</summary>
    private const string TaskXmlNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    /// <summary>生成 unattend.xml 内容（跳过 OOBE、默认启用内置 Administrator、zh-CN、WORKGROUP）。</summary>
    /// <param name="emitFirstBootEvidence">为 true 时注入首登系统任务（证据标记 + 自清理）。</param>
    /// <param name="evidenceShareUnc">证据共享 UNC（可选；空则只写本地）。</param>
    /// <param name="cleanup">首登自清理动作清单（可选）。</param>
    /// <param name="drivers">首登延后驱动与显卡保护节点（可选）。</param>
    /// <param name="postDeployEnabled">为 true 时追加部署后首登一次性任务注册命令。</param>
    /// <returns>XML 文本。</returns>
    public static string BuildXml(
        bool emitFirstBootEvidence = false,
        string? evidenceShareUnc = null,
        DeploymentCleanup? cleanup = null,
        DeploymentDriverFirstLogon? drivers = null,
        bool postDeployEnabled = false)
    {
        var xml = """
           <?xml version="1.0" encoding="utf-8"?>
           <unattend xmlns="urn:schemas-microsoft-com:unattend">
             <settings pass="windowsPE">
               <component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <InputLocale>0804:00000804</InputLocale>
                 <SystemLocale>zh-CN</SystemLocale>
                 <UILanguage>zh-CN</UILanguage>
                 <UserLocale>zh-CN</UserLocale>
               </component>
             </settings>
             <settings pass="specialize">
               <component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <Identification>
                   <JoinWorkgroup>WORKGROUP</JoinWorkgroup>
                 </Identification>
               </component>
               <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <ComputerName>*</ComputerName>
               </component>
               <component name="Microsoft-Windows-Deployment" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <RunSynchronous>
                   <RunSynchronousCommand wcm:action="add">
                     <Order>1</Order>
                     <Path>cmd /c net user Administrator /active:yes</Path>
                   </RunSynchronousCommand>
                   <RunSynchronousCommand wcm:action="add">
                     <Order>2</Order>
                     <Path>cmd /c reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE" /v BypassNRO /t REG_DWORD /d 1 /f</Path>
                   </RunSynchronousCommand>
                   <!--FirstBootEvidence-->
                 </RunSynchronous>
               </component>
             </settings>
             <settings pass="oobeSystem">
               <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <AutoLogon>
                   <Enabled>true</Enabled>
                   <LogonCount>1</LogonCount>
                   <Username>Administrator</Username>
                 </AutoLogon>
                 <OOBE>
                   <HideEULAPage>true</HideEULAPage>
                   <HideLocalAccountScreen>true</HideLocalAccountScreen>
                   <HideOnlineAccountScreens>true</HideOnlineAccountScreens>
                   <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>
                   <ProtectYourPC>3</ProtectYourPC>
                 </OOBE>
                 <UserAccounts>
                   <LocalAccounts>
                     <LocalAccount wcm:action="add">
                       <Group>Administrators</Group>
                       <Name>Administrator</Name>
                     </LocalAccount>
                   </LocalAccounts>
                 </UserAccounts>
                 <TimeZone>China Standard Time</TimeZone>
               </component>
               <component name="Microsoft-Windows-International-Core" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                 <InputLocale>0804:00000804</InputLocale>
                 <SystemLocale>zh-CN</SystemLocale>
                 <UILanguage>zh-CN</UILanguage>
                 <UserLocale>zh-CN</UserLocale>
               </component>
             </settings>
           </unattend>
           """;
        var needsTask = FirstLogonScriptBuilder.NeedsScript(emitFirstBootEvidence, cleanup, drivers);
        var injected = new StringBuilder();
        if (needsTask)
        {
            injected.Append(BuildCommandElement(3, FirstLogonScriptBuilder.BuildTaskRegisterCommand()));
        }

        if (postDeployEnabled)
        {
            injected.Append(BuildCommandElement(needsTask ? 4 : 3, PostDeployConstants.LaunchTaskRegisterCommand));
        }

        return xml.Replace(
            FirstLogonPlaceholder,
            injected.ToString(),
            StringComparison.Ordinal);
    }

    /// <summary>生成部署后首登一次性任务 XML（登录触发延迟 20 秒，Users 组最高权限，启动 DesktopOps 软件安装页）。</summary>
    /// <returns>任务计划 XML 文本（UTF-16 声明；Task Scheduler 不接受无 BOM UTF-8）。</returns>
    public static string BuildPostDeployTaskXml()
    {
        XNamespace ns = TaskXmlNamespace;
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(
                ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(
                    ns + "RegistrationInfo",
                    new XElement(ns + "Author", "DesktopOps"),
                    new XElement(
                        ns + "Description",
                        "DesktopOps 部署后一次性软件安装任务：首次交互登录时启动 DesktopOps（"
                            + PostDeployConstants.AppLaunchArguments + "）。")),
                new XElement(
                    ns + "Triggers",
                    new XElement(
                        ns + "LogonTrigger",
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "Delay", "PT20S"))),
                new XElement(
                    ns + "Principals",
                    new XElement(
                        ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(ns + "GroupId", "S-1-5-32-545"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(
                    ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "true"),
                    new XElement(ns + "StartWhenAvailable", "true"),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S")),
                new XElement(
                    ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(
                        ns + "Exec",
                        new XElement(
                            ns + "Command",
                            InOsInstalledAppDirectory + "\\" + PostDeployConstants.AppExecutableName),
                        new XElement(ns + "Arguments", PostDeployConstants.AppLaunchArguments),
                        new XElement(ns + "WorkingDirectory", InOsInstalledAppDirectory)))));
        return document.ToString();
    }

    /// <summary>向源 unattend XML 注入首登系统任务命令（specialize 的 Microsoft-Windows-Deployment\RunSynchronous，幂等）。</summary>
    /// <param name="xml">源 XML 全文。</param>
    /// <param name="postDeployEnabled">为 true 时同时注入部署后首登一次性任务注册命令。</param>
    /// <returns>注入后的 XML 全文。</returns>
    internal static string InjectFirstLogonTask(string xml, bool postDeployEnabled = false)
        => InjectTaskCommands(xml, firstLogon: true, postDeploy: postDeployEnabled);

    /// <summary>向源 unattend XML 注入首登任务与/或部署后首登一次性任务注册命令（幂等，Order 唯一）。</summary>
    /// <param name="xml">源 XML 全文。</param>
    /// <param name="firstLogon">是否注入首登任务（证据标记 + 自清理）。</param>
    /// <param name="postDeploy">是否注入部署后首登一次性任务注册命令。</param>
    /// <returns>注入后的 XML 全文。</returns>
    internal static string InjectTaskCommands(string xml, bool firstLogon, bool postDeploy)
    {
        var document = XDocument.Parse(xml);
        var root = document.Root ?? throw new InvalidOperationException("unattend 源文件缺少根元素。");
        var ns = root.Name.Namespace;

        var specialize = root.Elements(ns + "settings")
            .FirstOrDefault(element => string.Equals((string?)element.Attribute("pass"), "specialize", StringComparison.Ordinal));
        if (specialize is null)
        {
            specialize = new XElement(ns + "settings", new XAttribute("pass", "specialize"));
            root.Add(specialize);
        }

        var deployment = specialize.Elements(ns + "component")
            .FirstOrDefault(element => string.Equals((string?)element.Attribute("name"), "Microsoft-Windows-Deployment", StringComparison.Ordinal));
        if (deployment is null)
        {
            deployment = new XElement(
                ns + "component",
                new XAttribute("name", "Microsoft-Windows-Deployment"),
                new XAttribute("processorArchitecture", "amd64"),
                new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                new XAttribute("language", "neutral"),
                new XAttribute("versionScope", "nonSxS"));
            specialize.Add(deployment);
        }

        var runSynchronous = deployment.Element(ns + "RunSynchronous");
        if (runSynchronous is null)
        {
            runSynchronous = new XElement(ns + "RunSynchronous");
            deployment.Add(runSynchronous);
        }

        var commands = new List<string>(2);
        if (firstLogon)
        {
            commands.Add(FirstLogonScriptBuilder.BuildTaskRegisterCommand());
        }

        if (postDeploy)
        {
            commands.Add(PostDeployConstants.LaunchTaskRegisterCommand);
        }

        foreach (var command in commands)
        {
            var exists = runSynchronous.Elements(ns + "RunSynchronousCommand")
                .Any(item => string.Equals((string?)item.Element(ns + "Path"), command, StringComparison.Ordinal));
            if (exists)
            {
                continue;
            }

            var nextOrder = 1;
            foreach (var order in runSynchronous.Elements(ns + "RunSynchronousCommand")
                         .Select(item => int.TryParse((string?)item.Element(ns + "Order"), out var value) ? value : 0))
            {
                if (order >= nextOrder)
                {
                    nextOrder = order + 1;
                }
            }

            runSynchronous.Add(new XElement(
                ns + "RunSynchronousCommand",
                new XAttribute(Wcm + "action", "add"),
                new XElement(ns + "Order", nextOrder),
                new XElement(ns + "Path", command)));
        }

        var declaration = document.Declaration is null ? string.Empty : document.Declaration + Environment.NewLine;
        return declaration + root.ToString(SaveOptions.DisableFormatting) + Environment.NewLine;
    }

    private static string BuildCommandElement(int order, string path)
        => new XElement(
                Ns + "RunSynchronousCommand",
                new XAttribute(Wcm + "action", "add"),
                new XElement(Ns + "Order", order),
                new XElement(Ns + "Path", path))
            .ToString(SaveOptions.DisableFormatting);

    /// <summary>写入 unattend.xml（dry-run 只渲染预览；提供 sourcePath 则复制其内容，缺省用内置默认 XML）。</summary>
    /// <param name="targetPath">目标路径（如 W:\Windows\Panther\unattend.xml）。</param>
    /// <param name="options">模式。</param>
    /// <param name="sourcePath">unattend 源文件路径（可选；缺省用内置默认 XML）。</param>
    /// <param name="emitFirstBootEvidence">是否写入首次登录证据标记。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static Task<StageStepResult> RunAsync(
        string targetPath,
        StageExecutionOptions options,
        string? sourcePath = null,
        bool emitFirstBootEvidence = false,
        CancellationToken cancellationToken = default)
        => RunAsync(
            new UnattendWriteRequest
            {
                TargetPath = targetPath,
                SourcePath = sourcePath,
                EmitFirstBootEvidence = emitFirstBootEvidence
            },
            options,
            cancellationToken);

    /// <summary>写入 unattend.xml：可选注入首登系统任务（证据标记 + 自清理），并在需要时写入首登脚本。</summary>
    /// <param name="request">写入请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>步骤结果。</returns>
    public static async Task<StageStepResult> RunAsync(
        UnattendWriteRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TargetPath);
        var targetPath = request.TargetPath;
        var sourcePath = request.SourcePath;
        var sourceContent = request.SourceContent;
        var needsFirstLogon = FirstLogonScriptBuilder.NeedsScript(request.EmitFirstBootEvidence, request.Cleanup, request.FirstLogonDrivers);
        var needsInjection = needsFirstLogon || request.PostDeployEnabled;
        var commandLine = sourceContent is not null
            ? "写入 " + targetPath + "（使用预读的 unattend 内容）"
            : sourcePath is null ? "写入 " + targetPath : "复制 " + sourcePath + " → " + targetPath;
        if (needsFirstLogon)
        {
            commandLine += "（含首登任务 " + FirstLogonScriptBuilder.TaskName + "）";
        }

        if (request.PostDeployEnabled)
        {
            commandLine += "（含部署后首登任务 " + PostDeployConstants.LaunchTaskName + "）";
        }

        if (request.FirstLogonScripts.Count > 0)
        {
            commandLine += "（含外置首登脚本 " + request.FirstLogonScripts.Count + " 个）";
        }

        if (options.DryRun)
        {
            var preview = sourceContent is not null
                ? sourceContent
                : sourcePath is null
                    ? BuildXml(
                        request.EmitFirstBootEvidence,
                        request.EvidenceShareUnc,
                        request.Cleanup,
                        postDeployEnabled: request.PostDeployEnabled)
                    : "复制 " + sourcePath + " 到 " + targetPath
                      + (needsFirstLogon ? "（注入首登任务 " + FirstLogonScriptBuilder.TaskName + "）" : string.Empty)
                      + (request.PostDeployEnabled
                          ? "（注入部署后首登任务 " + PostDeployConstants.LaunchTaskName + "）"
                          : string.Empty);
            return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Planned, null, null, preview);
        }

        if (needsFirstLogon && string.IsNullOrWhiteSpace(request.FirstLogonScriptPath))
        {
            return new StageStepResult(
                StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null,
                "需要写入首登任务但未提供 FirstLogonScriptPath。");
        }

        if (request.PostDeployEnabled && string.IsNullOrWhiteSpace(request.PostDeployTaskXmlPath))
        {
            return new StageStepResult(
                StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null,
                "启用部署后自动安装但未提供 PostDeployTaskXmlPath。");
        }

        if (request.FirstLogonScripts.Count > 0 && string.IsNullOrWhiteSpace(request.ScriptsDirectory))
        {
            return new StageStepResult(
                StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null,
                "存在外置首登脚本但未提供 ScriptsDirectory。");
        }

        foreach (var script in request.FirstLogonScripts)
        {
            if (string.IsNullOrWhiteSpace(script.FileName)
                || !string.Equals(Path.GetFileName(script.FileName), script.FileName, StringComparison.Ordinal))
            {
                return new StageStepResult(
                    StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null,
                    "外置首登脚本文件名非法：" + script.FileName);
            }
        }

        try
        {
            string xml;
            if (sourceContent is not null)
            {
                xml = needsInjection ? InjectTaskCommands(sourceContent, needsFirstLogon, request.PostDeployEnabled) : sourceContent;
            }
            else if (sourcePath is not null)
            {
                if (!File.Exists(sourcePath))
                {
                    return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null, "unattend 源文件不存在：" + sourcePath);
                }

                var text = await File.ReadAllTextAsync(sourcePath, cancellationToken).ConfigureAwait(false);
                xml = needsInjection ? InjectTaskCommands(text, needsFirstLogon, request.PostDeployEnabled) : text;
            }
            else
            {
                xml = BuildXml(
                    request.EmitFirstBootEvidence,
                    request.EvidenceShareUnc,
                    request.Cleanup,
                    request.FirstLogonDrivers,
                    request.PostDeployEnabled);
            }

            // Windows 会按 schema 拒绝 CommandLine 超过 1024 字符的 oobeSystem 应答文件；写入前先阻断，避免部署后无法开机。
            var invalid = ValidateFirstLogonCommandLines(xml);
            if (invalid is not null)
            {
                return new StageStepResult(StepId, "写入 unattend.xml", commandLine, StageStepOutcome.Failed, null, invalid);
            }

            if (request.PostDeployEnabled)
            {
                var taskXmlPath = request.PostDeployTaskXmlPath!;
                var taskXmlDirectory = Path.GetDirectoryName(taskXmlPath);
                if (!string.IsNullOrEmpty(taskXmlDirectory))
                {
                    Directory.CreateDirectory(taskXmlDirectory);
                }

                // Task Scheduler 的 schtasks /Create /XML 要求任务 XML 为 Unicode（UTF-16）；UTF-8 会报“无法切换编码”。
                await File.WriteAllTextAsync(taskXmlPath, BuildPostDeployTaskXml(), Encoding.Unicode, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (request.FirstLogonScripts.Count > 0)
            {
                var scriptsDirectory = request.ScriptsDirectory!;
                Directory.CreateDirectory(scriptsDirectory);
                // Windows PowerShell 5.1 仅对带 BOM 的 .ps1 按 UTF-8 解析；脚本内含中文，必须写 BOM。
                var bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                foreach (var script in request.FirstLogonScripts)
                {
                    await File.WriteAllTextAsync(
                        Path.Combine(scriptsDirectory, script.FileName),
                        script.Content,
                        bom,
                        cancellationToken).ConfigureAwait(false);
                }
            }

            var blankAccounts = FindBlankPasswordAccounts(xml);
            if (blankAccounts.Count > 0)
            {
                var setupCompletePath = ResolveSetupCompleteScriptPath(request);
                if (!string.IsNullOrWhiteSpace(setupCompletePath))
                {
                    var setupCompleteDirectory = Path.GetDirectoryName(setupCompletePath);
                    if (!string.IsNullOrEmpty(setupCompleteDirectory))
                    {
                        Directory.CreateDirectory(setupCompleteDirectory);
                    }

                    // 空密码账户在较新 Windows 上会带“必须更改密码”标记；SetupComplete.cmd 在账户创建后、首次登录前以 SYSTEM 运行，清除该标记。
                    var setupComplete = BuildSetupCompleteScript(blankAccounts[0]);
                    if (File.Exists(setupCompletePath))
                    {
                        var existing = await File.ReadAllTextAsync(setupCompletePath, cancellationToken).ConfigureAwait(false);
                        if (!existing.Contains(SetupCompleteMarker, StringComparison.Ordinal))
                        {
                            setupComplete = existing.TrimEnd() + "\r\n" + setupComplete;
                        }
                    }

                    await File.WriteAllTextAsync(setupCompletePath, setupComplete, new UTF8Encoding(false), cancellationToken)
                        .ConfigureAwait(false);
                    commandLine += "（含空密码首登免改密 SetupComplete.cmd）";
                }
            }

            var directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(targetPath, xml, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);

            if (needsFirstLogon)
            {
                var taskXmlPath = Path.Combine(
                    ResolveScriptsDirectory(request),
                    FirstLogonScriptBuilder.TaskXmlFileName);
                var taskXmlDirectory = Path.GetDirectoryName(taskXmlPath);
                if (!string.IsNullOrEmpty(taskXmlDirectory))
                {
                    Directory.CreateDirectory(taskXmlDirectory);
                }

                await File.WriteAllTextAsync(
                    taskXmlPath,
                    FirstLogonScriptBuilder.BuildTaskXml(),
                    Encoding.Unicode,
                    cancellationToken).ConfigureAwait(false);

                var scriptPath = request.FirstLogonScriptPath!;
                var scriptDirectory = Path.GetDirectoryName(scriptPath);
                if (!string.IsNullOrEmpty(scriptDirectory))
                {
                    Directory.CreateDirectory(scriptDirectory);
                }

                var script = FirstLogonScriptBuilder.BuildScript(
                    request.EmitFirstBootEvidence,
                    request.EvidenceShareUnc,
                    request.Cleanup,
                    request.JobId,
                    request.FirstLogonDrivers);
                await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(false), cancellationToken)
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

    private static string ResolveScriptsDirectory(UnattendWriteRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ScriptsDirectory))
        {
            return request.ScriptsDirectory;
        }

        var pantherDirectory = Path.GetDirectoryName(request.TargetPath);
        if (pantherDirectory is not null
            && string.Equals(Path.GetFileName(pantherDirectory), "Panther", StringComparison.OrdinalIgnoreCase))
        {
            var windowsDirectory = Path.GetDirectoryName(pantherDirectory);
            if (!string.IsNullOrEmpty(windowsDirectory))
            {
                return Path.Combine(windowsDirectory, "Setup", "Scripts", "DesktopOps");
            }
        }

        var scriptDirectory = Path.GetDirectoryName(request.FirstLogonScriptPath);
        return string.IsNullOrEmpty(scriptDirectory) ? Path.GetTempPath() : scriptDirectory;
    }

    private static List<string> FindBlankPasswordAccounts(string xml)
    {
        var accounts = new List<string>();
        try
        {
            var document = XDocument.Parse(xml);
            var ns = document.Root?.Name.Namespace ?? Ns;
            foreach (var account in document.Descendants(ns + "LocalAccounts").Elements(ns + "LocalAccount"))
            {
                var name = account.Element(ns + "Name")?.Value.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var password = account.Element(ns + "Password");
                if (password is null)
                {
                    accounts.Add(name);
                    continue;
                }

                var value = password.Element(ns + "Value")?.Value ?? string.Empty;
                var plainText = string.Equals(
                    password.Element(ns + "PlainText")?.Value,
                    "true",
                    StringComparison.OrdinalIgnoreCase);
                if (plainText && value.Length == 0)
                {
                    accounts.Add(name);
                }
            }
        }
        catch (XmlException)
        {
        }

        return accounts;
    }

    private static string? ResolveSetupCompleteScriptPath(UnattendWriteRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.SetupCompleteScriptPath))
        {
            return request.SetupCompleteScriptPath;
        }

        var pantherDirectory = Path.GetDirectoryName(request.TargetPath);
        if (pantherDirectory is null
            || !string.Equals(Path.GetFileName(pantherDirectory), "Panther", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var windowsDirectory = Path.GetDirectoryName(pantherDirectory);
        return windowsDirectory is null
            ? null
            : Path.Combine(windowsDirectory, "Setup", "Scripts", "SetupComplete.cmd");
    }

    /// <summary>生成 SetupComplete.cmd 内容：清除空密码账户的首次登录强制改密标记，使其可免密直接登录。</summary>
    /// <param name="accountName">账户名。</param>
    /// <returns>脚本全文（纯 ASCII，账户名以 UTF-8 Base64 传递以避免 cmd 代码页与转义问题）。</returns>
    internal static string BuildSetupCompleteScript(string accountName)
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(accountName));
        var lines = new[]
        {
            "@echo off",
            SetupCompleteMarker + ": clear must-change-password flag for a blank-password local account.",
            "set \"DESKTOPOPS_ACCOUNT_B64=" + encoded + "\"",
            "powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"$ErrorActionPreference='SilentlyContinue';"
                + "$n=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($env:DESKTOPOPS_ACCOUNT_B64));"
                + "$u=[ADSI]('WinNT://./'+$n+',user');"
                + "try{$u.SetPassword('')}catch{};"
                + "$u.PasswordExpired=0;"
                + "[int]$f=$u.UserFlags.Value;$u.UserFlags.Value=$f -bor 0x10000;"
                + "$u.SetInfo()\"",
            "exit /b 0"
        };
        return string.Join("\r\n", lines) + "\r\n";
    }

    private static string? ValidateFirstLogonCommandLines(string xml)
    {        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (XmlException exception)
        {
            return "unattend XML 解析失败：" + exception.Message;
        }

        if (document.Root is null)
        {
            return "unattend XML 缺少根元素。";
        }

        var ns = document.Root.Name.Namespace;
        foreach (var command in document.Descendants(ns + "SynchronousCommand"))
        {
            var line = command.Element(ns + "CommandLine")?.Value;
            if (line is not null && line.Length > UnattendBuilder.MaxFirstLogonCommandLength)
            {
                var order = command.Element(ns + "Order")?.Value ?? "?";
                return string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"unattend FirstLogonCommands 第 {order} 条命令行长度为 {line.Length}，超过 Windows 上限 {UnattendBuilder.MaxFirstLogonCommandLength} 字符，oobeSystem 应答文件会被拒绝。");
            }
        }

        return null;
    }
}
