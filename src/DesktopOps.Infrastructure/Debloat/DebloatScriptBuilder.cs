using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Manifests.Debloat;

namespace DesktopOps.Infrastructure.Debloat;

/// <summary>单个 debloat 阶段的脚本。</summary>
/// <param name="StepId">阶段标识（debloat-appx-NN / debloat-optimize / debloat-defender）。</param>
/// <param name="Script">PowerShell 脚本全文（ASCII）。</param>
/// <param name="DryRun">是否演练。</param>
/// <param name="RebootRequired">该阶段是否可能需要重启。</param>
public sealed record DebloatPhaseScript(
    string StepId,
    string Script,
    bool DryRun,
    bool RebootRequired);

/// <summary>把 debloat 清单编译为可执行阶段脚本与首登命令。</summary>
public static class DebloatScriptBuilder
{
    /// <summary>单条 FirstLogonCommand 命令行的最大长度（Windows 上限 32767，留余量）。</summary>
    public const int MaxCommandLineLength = 30000;

    /// <summary>winget（App Installer）强制保护名单：即使旧草稿或手工清单将其标为删除也不允许移除。</summary>
    public static readonly IReadOnlyList<string> MandatoryAppxProtectedNames = ["Microsoft.DesktopAppInstaller"];

    private const string EncodedCommandPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    private const string LogDirectory = @"C:\ProgramData\DesktopOps\debloat";
    private const string LogPath = LogDirectory + @"\first-logon.log";
    private const string DefenderResultPath = LogDirectory + @"\defender-result.json";
    private const string DefenderInnerPath = LogDirectory + @"\defender-phase.ps1";
    private const string DefenderTaskName = "DesktopOps-Debloat-Defender";

    /// <summary>生成全部阶段脚本（AppX 按编码长度自动分批，随后优化与 Defender）。</summary>
    /// <param name="set">已校验清单集合。</param>
    /// <param name="dryRun">是否演练。</param>
    /// <returns>阶段脚本列表。</returns>
    public static IReadOnlyList<DebloatPhaseScript> BuildPhases(DebloatManifestSet set, bool dryRun)
    {
        ArgumentNullException.ThrowIfNull(set);
        var phases = new List<DebloatPhaseScript>();
        phases.AddRange(BuildAppxPhases(set.AppxSelection, dryRun, viaSystemTask: !dryRun));
        if (HasOptimizations(set.Optimizations))
        {
            phases.Add(BuildOptimizePhase(set.Optimizations, dryRun, viaSystemTask: !dryRun));
        }

        if (set.Optimizations.DefenderPolicy?.Enabled == true)
        {
            phases.Add(BuildDefenderPhase(set.Optimizations.DefenderPolicy, dryRun));
        }

        return phases;
    }

    /// <summary>生成 unattend FirstLogonCommands（在 DNS 兜底之后追加）。</summary>
    /// <param name="set">已校验清单集合。</param>
    /// <returns>首登命令列表（可能为空）。</returns>
    public static IReadOnlyList<FirstLogonCommandSpec> BuildFirstLogonCommands(DebloatManifestSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        var commands = new List<FirstLogonCommandSpec>();

        // 首登命令同样走已实测的 SYSTEM 计划任务路径（Remove-AppxPackage -AllUsers /
        // 受限 HKLM 策略键在普通用户会话可能失败）；工作脚本先分块落盘再以 SYSTEM 任务执行，
        // 避免单条 EncodedCommand 超过 Windows 命令行上限。
        AddFirstLogonAppxCommands(commands, set.AppxSelection);
        if (HasOptimizations(set.Optimizations))
        {
            AddFirstLogonOptimizeCommands(commands, set.Optimizations);
        }

        if (set.Optimizations.DefenderPolicy?.Enabled == true)
        {
            // 首登命令行有 32767 字符上限：Defender 工作脚本分块落盘，
            // 再以 SYSTEM 计划任务执行并回收结果（双层嵌套会超出命令行上限）。
            var defender = set.Optimizations.DefenderPolicy;
            foreach (var (stepId, script) in BuildDefenderStageScripts(defender))
            {
                AddCommand(commands, stepId, script);
            }

            AddCommand(
                commands,
                "debloat-defender-run",
                Wrap(
                    "debloat-defender",
                    new { dryRun = false },
                    DefenderRunBody,
                    rebootRequired: true,
                    extraHelpers: DefenderHelpers,
                    helperSet: BaseHelpers + TaskHelpers));
        }

        return commands;
    }

    /// <summary>把脚本编码为 powershell.exe -EncodedCommand 命令行（UTF-16LE Base64）。</summary>
    /// <param name="script">脚本全文。</param>
    /// <returns>命令行。</returns>
    public static string EncodeCommand(string script)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(script);
        return EncodedCommandPrefix + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }

    private static void AddCommand(List<FirstLogonCommandSpec> commands, string stepId, string script)
    {
        var commandLine = EncodeCommand(script);
        if (commandLine.Length > MaxCommandLineLength)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FirstLogonCommand '{stepId}' exceeds {MaxCommandLineLength} characters."));
        }

        commands.Add(new FirstLogonCommandSpec("DesktopOps debloat " + stepId, commandLine));
    }

    private static List<DebloatPhaseScript> BuildAppxPhases(
        AppxSelectionManifest selection,
        bool dryRun,
        bool viaSystemTask)
    {
        var targets = FilterRemovalTargets(selection, targets: null);
        if (targets.Count == 0)
        {
            return [];
        }

        var batches = new List<List<string>>();
        if (viaSystemTask)
        {
            // 远程载荷经临时文件传入，无命令行长度限制：SYSTEM 任务一次装下全部目标。
            batches.Add(targets);
        }
        else
        {
            var current = new List<string>();
            foreach (var target in targets)
            {
                current.Add(target);
                var candidateId = string.Create(
                    CultureInfo.InvariantCulture,
                    $"debloat-appx-{batches.Count + 1:00}");
                var candidate = BuildAppxScript(selection, current, candidateId, dryRun, viaSystemTask);
                if (EncodeCommand(candidate).Length > MaxCommandLineLength && current.Count > 1)
                {
                    current.RemoveAt(current.Count - 1);
                    batches.Add(current);
                    current = [target];
                }
            }

            if (current.Count > 0)
            {
                batches.Add(current);
            }
        }

        var phases = new List<DebloatPhaseScript>(batches.Count);
        for (var index = 0; index < batches.Count; index++)
        {
            var stepId = string.Create(
                CultureInfo.InvariantCulture,
                $"debloat-appx-{index + 1:00}");
            var script = BuildAppxScript(selection, batches[index], stepId, dryRun, viaSystemTask);
            if (!viaSystemTask && EncodeCommand(script).Length > MaxCommandLineLength)
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"AppX batch '{stepId}' cannot fit into one encoded command (length {EncodeCommand(script).Length}, script {script.Length})."));
            }

            phases.Add(new DebloatPhaseScript(stepId, script, dryRun, RebootRequired: false));
        }

        return phases;
    }

    private static string[] EffectiveProtectedNames(AppxSelectionManifest selection)
        => (selection.Protected ?? [])
            .Concat(MandatoryAppxProtectedNames)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static List<string> FilterRemovalTargets(AppxSelectionManifest selection, IEnumerable<string>? targets)
        => (targets ?? selection.Packages
            .Where(static package => package.Remove == true)
            .Select(static package => package.Name!))
            .Where(name => !string.IsNullOrWhiteSpace(name)
                && !MandatoryAppxProtectedNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string BuildAppxScript(
        AppxSelectionManifest selection,
        List<string> targets,
        string stepId,
        bool dryRun,
        bool viaSystemTask)
    {
        var batchTargets = FilterRemovalTargets(selection, targets);
        var allTargets = FilterRemovalTargets(selection, null).ToArray();
        var protectedNames = EffectiveProtectedNames(selection);
        var payload = new
        {
            dryRun,
            targets = batchTargets.ToArray(),
            allTargets,
            protectedNames
        };
        if (!viaSystemTask)
        {
            return Wrap(stepId, payload, AppxBody, rebootRequired: false);
        }

        // Remove-AppxPackage -AllUsers 在 WinRM 远程会话中返回 0x80070002，须落到本机 SYSTEM 计划任务执行。
        var innerPayload = new
        {
            dryRun,
            targets = batchTargets.ToArray(),
            allTargets,
            protectedNames,
            resultPath = LogDirectory + @"\" + stepId + "-result.json"
        };
        return BuildSystemTaskPhaseScript(
            stepId,
            innerPayload,
            AppxBody,
            "$details = [pscustomobject]@{ via = $via; remaining = @($innerResult.details.remaining); remainingProvisioned = @($innerResult.details.remainingProvisioned); remainingDependencies = @($innerResult.details.remainingDependencies) }",
            480);
    }

    private const int FirstLogonChunkSize = 6000;
    private const string FirstLogonAppxTaskTag = "debloat-appx-01";
    private const string FirstLogonOptimizeTaskTag = "debloat-optimize";

    private static void AddFirstLogonAppxCommands(
        List<FirstLogonCommandSpec> commands,
        AppxSelectionManifest selection)
    {
        var targets = FilterRemovalTargets(selection, targets: null);
        if (targets.Count == 0)
        {
            return;
        }

        var allTargets = targets.ToArray();
        var innerPayload = new
        {
            dryRun = false,
            targets = allTargets,
            allTargets,
            protectedNames = EffectiveProtectedNames(selection),
            resultPath = LogDirectory + @"\" + FirstLogonAppxTaskTag + "-result.json"
        };
        var innerScript = Wrap(
            FirstLogonAppxTaskTag + "-inner",
            innerPayload,
            AppxBody,
            rebootRequired: false,
            writeResultFile: true);
        AddFirstLogonStageCommands(commands, FirstLogonAppxTaskTag, innerScript);
        AddCommand(commands, FirstLogonAppxTaskTag, Wrap(
            FirstLogonAppxTaskTag,
            new { dryRun = false, summaryPath = LogDirectory + @"\appx-summary.json" },
            FirstLogonAppxRunBody,
            rebootRequired: false,
            helperSet: BaseHelpers + TaskHelpers));
    }

    private static void AddFirstLogonOptimizeCommands(
        List<FirstLogonCommandSpec> commands,
        OptimizationsManifest optimizations)
    {
        var innerPayload = new
        {
            dryRun = false,
            registryValues = optimizations.RegistryValues.Select(static item => new
            {
                item.Id,
                item.Hive,
                item.Key,
                item.Name,
                item.Type,
                item.Value
            }).ToArray(),
            scheduledTasks = optimizations.ScheduledTasks.Select(static item => new
            {
                item.Id,
                item.Path,
                item.Action
            }).ToArray(),
            resultPath = LogDirectory + @"\" + FirstLogonOptimizeTaskTag + "-result.json"
        };
        var innerScript = Wrap(
            FirstLogonOptimizeTaskTag + "-inner",
            innerPayload,
            OptimizeBody,
            rebootRequired: false,
            writeResultFile: true,
            helperSet: BaseHelpers + RegistryHelpers);
        AddFirstLogonStageCommands(commands, FirstLogonOptimizeTaskTag, innerScript);
        AddCommand(commands, FirstLogonOptimizeTaskTag, Wrap(
            FirstLogonOptimizeTaskTag,
            new { dryRun = false, summaryPath = LogDirectory + @"\optimize-summary.json" },
            FirstLogonOptimizeRunBody,
            rebootRequired: false,
            helperSet: BaseHelpers + TaskHelpers));
    }

    private static void AddFirstLogonStageCommands(
        List<FirstLogonCommandSpec> commands,
        string tag,
        string innerScript)
    {
        var innerPath = LogDirectory + @"\" + tag + "-phase.ps1";
        var chunkIndex = 0;
        for (var offset = 0; offset < innerScript.Length; offset += FirstLogonChunkSize)
        {
            var length = Math.Min(FirstLogonChunkSize, innerScript.Length - offset);
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(innerScript.Substring(offset, length)));
            var writeExpression = chunkIndex == 0
                ? "[IO.File]::WriteAllText($innerPath, $chunk, (New-Object System.Text.UTF8Encoding($false)))"
                : "[IO.File]::AppendAllText($innerPath, $chunk, (New-Object System.Text.UTF8Encoding($false)))";
            var script = string.Create(CultureInfo.InvariantCulture, $$"""
                $ErrorActionPreference = 'Stop'
                $innerPath = '{{innerPath}}'
                $chunk = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{encoded}}'))
                [IO.Directory]::CreateDirectory('{{LogDirectory}}') | Out-Null
                {{writeExpression}}
                """);
            chunkIndex++;
            AddCommand(
                commands,
                string.Create(CultureInfo.InvariantCulture, $"{tag}-stage-{chunkIndex:00}"),
                script);
        }
    }

    private const string FirstLogonAppxRunBody = """
        $via = 'system-task'
        $innerFile = 'C:\ProgramData\DesktopOps\debloat\debloat-appx-01-phase.ps1'
        $innerResult = $null
        if ([IO.File]::Exists($innerFile)) {
          $innerResult = Invoke-SystemTaskPhase $null 'debloat-appx-01' 480
          if ($null -eq $innerResult) {
            $via = 'admin-fallback'
            $innerOutput = @(& ([ScriptBlock]::Create([IO.File]::ReadAllText($innerFile))))
            if ($innerOutput.Count -gt 0) { $innerResult = $innerOutput[$innerOutput.Count - 1] }
          }
        }
        else { $via = 'phase-file-missing' }
        if ($null -ne $innerResult) {
          foreach ($item in @($innerResult.changes)) { [void]$changes.Add($item) }
          foreach ($item in @($innerResult.skipped)) { [void]$skippedItems.Add($item) }
          foreach ($item in @($innerResult.errors)) { if ($null -ne $item) { [void]$errors.Add([string]$item) } }
          foreach ($item in @($innerResult.warnings)) { if ($null -ne $item) { [void]$warnings.Add([string]$item) } }
          $verified = [bool]$innerResult.verified
          $details = [pscustomobject]@{ via = $via; remaining = @($innerResult.details.remaining); remainingProvisioned = @($innerResult.details.remainingProvisioned); remainingDependencies = @($innerResult.details.remainingDependencies) }
        }
        else {
          $verified = $false
          Add-Skip 'debloat-appx-01' 'inner-result-missing'
          [void]$warnings.Add('inner-result-missing: debloat-appx-01')
          $details = [pscustomobject]@{ via = $via }
        }
        try {
          $summaryPath = [string]$data.summaryPath
          if ($summaryPath) {
            $summary = [pscustomobject]@{
              stepId = 'debloat-appx-01'
              via = $via
              changes = @($changes).Count
              skipped = @($skippedItems).Count
              verified = $verified
              remaining = @($details.remaining)
              remainingProvisioned = @($details.remainingProvisioned)
              remainingDependencies = @($details.remainingDependencies)
            }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($summaryPath)) | Out-Null
            [IO.File]::WriteAllText($summaryPath, ($summary | ConvertTo-Json -Depth 6), (New-Object System.Text.UTF8Encoding($false)))
          }
        } catch {
          [void]$warnings.Add('summary-write-failed: debloat-appx-01')
        }
        """;

    private const string FirstLogonOptimizeRunBody = """
        $via = 'system-task'
        $innerFile = 'C:\ProgramData\DesktopOps\debloat\debloat-optimize-phase.ps1'
        $innerResult = $null
        if ([IO.File]::Exists($innerFile)) {
          $innerResult = Invoke-SystemTaskPhase $null 'debloat-optimize' 240
          if ($null -eq $innerResult) {
            $via = 'admin-fallback'
            $innerOutput = @(& ([ScriptBlock]::Create([IO.File]::ReadAllText($innerFile))))
            if ($innerOutput.Count -gt 0) { $innerResult = $innerOutput[$innerOutput.Count - 1] }
          }
        }
        else { $via = 'phase-file-missing' }
        if ($null -ne $innerResult) {
          foreach ($item in @($innerResult.changes)) { [void]$changes.Add($item) }
          foreach ($item in @($innerResult.skipped)) { [void]$skippedItems.Add($item) }
          foreach ($item in @($innerResult.errors)) { if ($null -ne $item) { [void]$errors.Add([string]$item) } }
          foreach ($item in @($innerResult.warnings)) { if ($null -ne $item) { [void]$warnings.Add([string]$item) } }
          $verified = [bool]$innerResult.verified
          $details = [pscustomobject]@{ via = $via }
        }
        else {
          $verified = $false
          Add-Skip 'debloat-optimize' 'inner-result-missing'
          [void]$warnings.Add('inner-result-missing: debloat-optimize')
          $details = [pscustomobject]@{ via = $via }
        }
        try {
          $summaryPath = [string]$data.summaryPath
          if ($summaryPath) {
            $summary = [pscustomobject]@{
              stepId = 'debloat-optimize'
              via = $via
              changes = @($changes).Count
              skipped = @($skippedItems).Count
              verified = $verified
            }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($summaryPath)) | Out-Null
            [IO.File]::WriteAllText($summaryPath, ($summary | ConvertTo-Json -Depth 6), (New-Object System.Text.UTF8Encoding($false)))
          }
        } catch {
          [void]$warnings.Add('summary-write-failed: debloat-optimize')
        }
        """;

    private static string BuildSystemTaskPhaseScript(
        string stepId,
        object innerPayload,
        string innerBody,
        string detailsMerge,
        int timeoutSeconds,
        string innerHelperSet = BaseHelpers)
    {
        var innerScript = Wrap(
            stepId + "-inner",
            innerPayload,
            innerBody,
            rebootRequired: false,
            writeResultFile: true,
            helperSet: innerHelperSet);
        var innerEncoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(innerScript));
        var body = string.Create(CultureInfo.InvariantCulture, $$"""
            $innerScript = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{innerEncoded}}'))
            $via = 'system-task'
            $innerResult = Invoke-SystemTaskPhase $innerScript '{{stepId}}' {{timeoutSeconds}}
            if ($null -eq $innerResult) {
                $via = 'admin-fallback'
                $innerOutput = @(& ([ScriptBlock]::Create($innerScript)))
                if ($innerOutput.Count -gt 0) {
                    $innerResult = $innerOutput[$innerOutput.Count - 1]
                }
            }
            if ($null -ne $innerResult) {
                foreach ($item in @($innerResult.changes)) { [void]$changes.Add($item) }
                foreach ($item in @($innerResult.skipped)) { [void]$skippedItems.Add($item) }
                foreach ($item in @($innerResult.errors)) { if ($null -ne $item) { [void]$errors.Add([string]$item) } }
                foreach ($item in @($innerResult.warnings)) { if ($null -ne $item) { [void]$warnings.Add([string]$item) } }
                $verified = [bool]$innerResult.verified
                {{detailsMerge}}
            }
            else {
                $verified = $false
                Add-Skip '{{stepId}}' 'inner-result-missing'
                [void]$warnings.Add('inner-result-missing: {{stepId}}')
                $details = [pscustomobject]@{ via = $via }
            }
            """);
        return Wrap(
            stepId,
            new { dryRun = false },
            body,
            rebootRequired: false,
            helperSet: BaseHelpers + TaskHelpers);
    }

    private static bool HasOptimizations(OptimizationsManifest optimizations)
        => optimizations.RegistryValues.Count > 0
            || optimizations.ScheduledTasks.Count > 0;

    private static DebloatPhaseScript BuildOptimizePhase(
        OptimizationsManifest optimizations,
        bool dryRun,
        bool viaSystemTask)
    {
        var payload = new
        {
            dryRun,
            registryValues = optimizations.RegistryValues.Select(static item => new
            {
                item.Id,
                item.Hive,
                item.Key,
                item.Name,
                item.Type,
                item.Value
            }).ToArray(),
            scheduledTasks = optimizations.ScheduledTasks.Select(static item => new
            {
                item.Id,
                item.Path,
                item.Action
            }).ToArray()
        };
        string script;
        if (viaSystemTask)
        {
            // 受限策略键（如 Policies\Microsoft\Dsh）拒绝 WinRM 会话令牌写入，须落到本机 SYSTEM 计划任务执行。
            var innerPayload = new
            {
                dryRun,
                registryValues = optimizations.RegistryValues.Select(static item => new
                {
                    item.Id,
                    item.Hive,
                    item.Key,
                    item.Name,
                    item.Type,
                    item.Value
                }).ToArray(),
                scheduledTasks = optimizations.ScheduledTasks.Select(static item => new
                {
                    item.Id,
                    item.Path,
                    item.Action
                }).ToArray(),
                resultPath = LogDirectory + @"\debloat-optimize-result.json"
            };
            script = BuildSystemTaskPhaseScript(
                "debloat-optimize",
                innerPayload,
                OptimizeBody,
                "$details = [pscustomobject]@{ via = $via }",
                240,
                innerHelperSet: BaseHelpers + RegistryHelpers);
        }
        else
        {
            script = Wrap(
                "debloat-optimize",
                payload,
                OptimizeBody,
                rebootRequired: false,
                helperSet: BaseHelpers + RegistryHelpers);
        }

        return new DebloatPhaseScript("debloat-optimize", script, dryRun, RebootRequired: false);
    }

    private static DebloatPhaseScript BuildDefenderPhase(DefenderPolicySection defender, bool dryRun)
    {
        var innerPayload = new
        {
            dryRun,
            resultPath = DefenderResultPath,
            tamperProtection = BuildTamperPayload(defender),
            policies = BuildRegistryPayload(defender.Policies),
            services = BuildServicePayload(defender.Services)
        };
        var innerScript = Wrap(
            "debloat-defender-inner",
            innerPayload,
            DefenderInnerBody,
            rebootRequired: defender.RebootRequired == true,
            writeResultFile: true,
            helperSet: BaseHelpers + RegistryHelpers + ServiceHelpers);
        var outerScript = BuildDefenderOuter(innerScript, dryRun);
        return new DebloatPhaseScript(
            "debloat-defender",
            outerScript,
            dryRun,
            RebootRequired: defender.RebootRequired == true);
    }

    private static object? BuildTamperPayload(DefenderPolicySection defender)
        => defender.TamperProtection is null
            ? null
            : new
            {
                defender.TamperProtection.Hive,
                defender.TamperProtection.Key,
                defender.TamperProtection.Name,
                defender.TamperProtection.Type,
                defender.TamperProtection.Value,
                allowAttempt = defender.TamperProtection.AllowAttempt == true
            };

    private static object[] BuildRegistryPayload(IEnumerable<DebloatRegistryItem> items)
        => items.Select(static item => (object)new
        {
            item.Id,
            item.Hive,
            item.Key,
            item.Name,
            item.Type,
            item.Value
        }).ToArray();

    private static object[] BuildServicePayload(IEnumerable<DebloatServiceItem> items)
        => items.Select(static item => (object)new
        {
            item.Id,
            item.Name,
            item.Startup,
            force = item.Force == true,
            optional = item.Optional == true
        }).ToArray();

    private static string BuildDefenderOuter(string innerScript, bool dryRun)
    {
        var innerEncoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(innerScript));
        var body = string.Create(CultureInfo.InvariantCulture, $$"""
            $innerScript = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{innerEncoded}}'))
            $via = 'system-task'
            $innerResult = $null
            if ($dryRun) {
                $via = 'dry-run-direct'
                $innerOutput = @(& ([ScriptBlock]::Create($innerScript)))
                if ($innerOutput.Count -gt 0) {
                    $innerResult = $innerOutput[$innerOutput.Count - 1]
                }
            }
            else {
                $innerResult = Invoke-DefenderSystemTask $innerScript
                if ($null -eq $innerResult) {
                    $via = 'admin-fallback'
                    $innerOutput = @(& ([ScriptBlock]::Create($innerScript)))
                    if ($innerOutput.Count -gt 0) {
                        $innerResult = $innerOutput[$innerOutput.Count - 1]
                    }
                }
            }
            if ($null -ne $innerResult) {
                foreach ($item in @($innerResult.changes)) { [void]$changes.Add($item) }
                foreach ($item in @($innerResult.skipped)) { [void]$skippedItems.Add($item) }
                foreach ($item in @($innerResult.errors)) { if ($null -ne $item) { [void]$errors.Add([string]$item) } }
                foreach ($item in @($innerResult.warnings)) { if ($null -ne $item) { [void]$warnings.Add([string]$item) } }
                $verified = [bool]$innerResult.verified
                $details = [pscustomobject]@{ via = $via }
            }
            else {
                $verified = $false
                Add-Skip 'defender' 'inner-result-missing'
                [void]$warnings.Add('inner-result-missing: defender')
                $details = [pscustomobject]@{ via = $via }
            }
            """);

        return Wrap(
            "debloat-defender",
            new { dryRun },
            body,
            rebootRequired: true,
            extraHelpers: DefenderHelpers,
            helperSet: BaseHelpers + TaskHelpers);
    }

    private static List<(string StepId, string Script)> BuildDefenderStageScripts(
        DefenderPolicySection defender)
    {
        var innerPayload = new
        {
            dryRun = false,
            resultPath = DefenderResultPath,
            tamperProtection = BuildTamperPayload(defender),
            policies = BuildRegistryPayload(defender.Policies),
            services = BuildServicePayload(defender.Services)
        };
        var innerScript = BuildDefenderInnerFile(innerPayload);

        const int chunkSize = 6000;
        var chunks = new List<string>();
        for (var offset = 0; offset < innerScript.Length; offset += chunkSize)
        {
            chunks.Add(innerScript.Substring(offset, Math.Min(chunkSize, innerScript.Length - offset)));
        }

        var stages = new List<(string StepId, string Script)>(chunks.Count);
        for (var index = 0; index < chunks.Count; index++)
        {
            var stepId = string.Create(
                CultureInfo.InvariantCulture,
                $"debloat-defender-stage-{index + 1:00}");
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(chunks[index]));
            var writeExpression = index == 0
                ? "[IO.File]::WriteAllText($innerPath, $chunk, (New-Object System.Text.UTF8Encoding($false)))"
                : "[IO.File]::AppendAllText($innerPath, $chunk, (New-Object System.Text.UTF8Encoding($false)))";
            var script = string.Create(CultureInfo.InvariantCulture, $$"""
                $ErrorActionPreference = 'Stop'
                $innerPath = '{{DefenderInnerPath}}'
                $chunk = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{encoded}}'))
                [IO.Directory]::CreateDirectory('{{LogDirectory}}') | Out-Null
                {{writeExpression}}
                [pscustomobject]@{
                    stepId = '{{stepId}}'
                    dryRun = $false
                    changes = @()
                    skipped = @()
                    verified = $true
                    wouldChange = $false
                    rebootRequired = $false
                    details = [pscustomobject]@{ chunk = {{index + 1}}; chunks = {{chunks.Count}} }
                } | ConvertTo-Json -Depth 8
                """);
            stages.Add((stepId, script));
        }

        return stages;
    }

    private static string BuildDefenderInnerFile(object innerPayload)
    {
        var encodedPayload = DebloatJson.Encode(innerPayload);
        return string.Create(CultureInfo.InvariantCulture, $$"""
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            $rawPayload = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{encodedPayload}}'))
            $data = $rawPayload | ConvertFrom-Json
            $dryRun = [bool]$data.dryRun
            $changes = New-Object System.Collections.ArrayList
            $skippedItems = New-Object System.Collections.ArrayList
            $verified = $true
            $details = $null
            $errors = New-Object System.Collections.ArrayList
            $warnings = New-Object System.Collections.ArrayList
            {{BaseHelpers}}
            {{RegistryHelpers}}
            {{ServiceHelpers}}
            try {
            {{DefenderInnerBody}}
            }
            finally {
                $result = [pscustomobject]@{
                    stepId = 'debloat-defender'
                    dryRun = $dryRun
                    changes = @($changes)
                    skipped = @($skippedItems)
                    verified = $verified
                    wouldChange = ($changes.Count -gt 0)
                    rebootRequired = $true
                    details = $details
                    errors = @($errors)
                    warnings = @($warnings)
                }
                try {
                    [IO.Directory]::CreateDirectory('{{LogDirectory}}') | Out-Null
                    $logLine = (Protect-Log ($result | ConvertTo-Json -Depth 8 -Compress)) + [Environment]::NewLine
                    [IO.File]::AppendAllText('{{LogPath}}', $logLine, (New-Object System.Text.UTF8Encoding($false)))
                } catch {
                    [void]$warnings.Add('log-write-failed')
                    $result.warnings = @($warnings)
                }
                try {
                    if ($data.resultPath) {
                        [IO.File]::WriteAllText([string]$data.resultPath, (Protect-Log ($result | ConvertTo-Json -Depth 8)), (New-Object System.Text.UTF8Encoding($false)))
                    }
                } catch {
                    $result.verified = $false
                    $result.errors = @($result.errors) + @('result-write-failed: ' + $_.Exception.Message)
                }
                $result
            }
            """);
    }

    private static string Wrap(
        string stepId,
        object payload,
        string body,
        bool rebootRequired,
        bool writeResultFile = false,
        string extraHelpers = "",
        string helperSet = BaseHelpers)
    {
        var encodedPayload = DebloatJson.Encode(payload);
        var resultFileBlock = writeResultFile
            ? """

                try {
                    if ($data.resultPath) {
                        [IO.File]::WriteAllText([string]$data.resultPath, (Protect-Log ($result | ConvertTo-Json -Depth 8)), (New-Object System.Text.UTF8Encoding($false)))
                    }
                } catch {
                    $result.verified = $false
                    $result.errors = @($result.errors) + @('result-write-failed: ' + $_.Exception.Message)
                }
            """
            : string.Empty;

        return string.Create(CultureInfo.InvariantCulture, $$"""
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            $rawPayload = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{encodedPayload}}'))
            $data = $rawPayload | ConvertFrom-Json
            $dryRun = [bool]$data.dryRun
            $changes = New-Object System.Collections.ArrayList
            $skippedItems = New-Object System.Collections.ArrayList
            $verified = $true
            $reboot = ${{(rebootRequired ? "true" : "false")}}
            $details = $null
            $errors = New-Object System.Collections.ArrayList
            $warnings = New-Object System.Collections.ArrayList
            {{helperSet}}
            {{extraHelpers}}
            try {
            {{body}}
            }
            finally {
                $result = [pscustomobject]@{
                    stepId = '{{stepId}}'
                    dryRun = $dryRun
                    changes = @($changes)
                    skipped = @($skippedItems)
                    verified = $verified
                    wouldChange = ($changes.Count -gt 0)
                    rebootRequired = $reboot
                    details = $details
                    errors = @($errors)
                    warnings = @($warnings)
                }
                try {
                    [IO.Directory]::CreateDirectory('{{LogDirectory}}') | Out-Null
                    $logLine = (Protect-Log ($result | ConvertTo-Json -Depth 8 -Compress)) + [Environment]::NewLine
                    [IO.File]::AppendAllText('{{LogPath}}', $logLine, (New-Object System.Text.UTF8Encoding($false)))
                } catch {
                    [void]$warnings.Add('log-write-failed')
                    $result.warnings = @($warnings)
                }
            {{resultFileBlock}}
                $result
            }
            """);
    }

    private const string BaseHelpers = """
        function Protect-Log([string]$text) {
            if (-not $text) { return $text }
            $t = $text
            $t = $t -replace '(?<=://)[^/\s:@]+:[^/\s@]+@', '<redacted>@'
            $t = $t -replace '(?i)(<(?:[A-Za-z0-9_.-]+:)?Password\b[^>]*>).*?(</(?:[A-Za-z0-9_.-]+:)?Password\s*>)', '$1<redacted>$2'
            $t = $t -replace '(?i)("(?:password|passwd|pwd|token|secret|api[_-]?key|access[_-]?token|refresh[_-]?token|authorization)"\s*:\s*)("(?:\\.|[^"\\])*"|[^,\s}\]]+)', '$1"<redacted>"'
            $t = $t -replace '(?i)(?<!\S)(--?(?:password|passwd|pwd|token|secret|api-key|apikey))\s+("[^"]*"|[^\s]+)', '$1 <redacted>'
            $t = $t -replace '(?i)\b(password|passwd|pwd|token|secret|api[_-]?key|access[_-]?token|refresh[_-]?token|authorization)(\s*[=:]\s*)("(?:\\.|[^"\\])*"|[^\s;,}\]]+)', '$1$2<redacted>'
            return $t
        }

        function Invoke-Native([scriptblock]$action) {
            $previous = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try {
                & $action
            }
            finally {
                $ErrorActionPreference = $previous
            }
        }

        function Add-Change([string]$target, $current, [string]$desired, [string]$action) {
            [void]$changes.Add([pscustomobject]@{ target = $target; current = $current; desired = $desired; action = $action })
        }

        function Add-Skip([string]$target, [string]$reason) {
            [void]$skippedItems.Add([pscustomobject]@{ target = $target; reason = $reason })
        }
        """;

    private const string TaskHelpers = """
        function Get-PhaseWaitAction([bool]$hasResult, [bool]$started, [int]$state, [bool]$deadlineReached) {
            if ($hasResult) { return 'Complete' }
            if ($started -and $state -ge 0 -and $state -ne 2 -and $state -ne 4) { return 'Fallback' }
            if ($deadlineReached) { return 'StopAndFallback' }
            return 'Wait'
        }

        function Get-TaskStateInfo([string]$taskName) {
            $info = [pscustomobject]@{ available = $false; state = -1; lastRunTime = [datetime]::MinValue }
            try {
                $service = New-Object -ComObject Schedule.Service
                $service.Connect()
                $task = $service.GetFolder('\').GetTask($taskName)
                $info.available = $true
                $info.state = [int]$task.State
                $info.lastRunTime = [datetime]$task.LastRunTime
            } catch { }
            return $info
        }

        function Invoke-SystemTaskPhase([string]$innerScript, [string]$tag, [int]$timeoutSeconds = 240) {
            [IO.Directory]::CreateDirectory('C:\ProgramData\DesktopOps\debloat') | Out-Null
            $innerPath = 'C:\ProgramData\DesktopOps\debloat\' + $tag + '-phase.ps1'
            $resultPath = 'C:\ProgramData\DesktopOps\debloat\' + $tag + '-result.json'
            if ($innerScript) {
                [IO.File]::WriteAllText($innerPath, $innerScript, (New-Object System.Text.UTF8Encoding($false)))
            }
            if (-not [IO.File]::Exists($innerPath)) {
                return $null
            }
            if ([IO.File]::Exists($resultPath)) {
                [IO.File]::Delete($resultPath)
            }
            $taskName = 'DesktopOps-Debloat-' + $tag
            $taskCommand = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + $innerPath + '"'
            $baseline = Get-TaskStateInfo $taskName
            $created = $false
            Invoke-Native { & schtasks.exe /Create /TN $taskName /SC ONCE /ST 23:59 /RU SYSTEM /RL HIGHEST /TR $taskCommand /F 2>$null } | Out-Null
            if ($LASTEXITCODE -eq 0) {
                $created = $true
                Invoke-Native { & schtasks.exe /Run /TN $taskName 2>$null } | Out-Null
                if ($LASTEXITCODE -ne 0) {
                    Invoke-Native { & schtasks.exe /Delete /TN $taskName /F 2>$null } | Out-Null
                    $created = $false
                }
            }
            $parsed = $null
            if ($created) {
                $started = $false
                $deadline = (Get-Date).AddSeconds($timeoutSeconds)
                while ($true) {
                    if ([IO.File]::Exists($resultPath)) {
                        try {
                            $parsed = [IO.File]::ReadAllText($resultPath) | ConvertFrom-Json
                            break
                        } catch { $parsed = $null }
                    }
                    $info = Get-TaskStateInfo $taskName
                    if ($info.available) {
                        if ($info.state -eq 2 -or $info.state -eq 4) {
                            $started = $true
                        }
                        elseif ($info.lastRunTime -gt $baseline.lastRunTime) {
                            $started = $true
                        }
                    }
                    $deadlineReached = (Get-Date) -ge $deadline
                    $action = Get-PhaseWaitAction $false $started $info.state $deadlineReached
                    if ($action -eq 'Fallback') {
                        break
                    }
                    if ($action -eq 'StopAndFallback') {
                        if ($info.available -and $info.state -eq 4) {
                            try {
                                $service = New-Object -ComObject Schedule.Service
                                $service.Connect()
                                $task = $service.GetFolder('\').GetTask($taskName)
                                $task.Stop(0)
                            } catch {
                                Invoke-Native { & schtasks.exe /End /TN $taskName 2>$null } | Out-Null
                            }
                            $stopDeadline = (Get-Date).AddSeconds(10)
                            while ((Get-Date) -lt $stopDeadline) {
                                $stopped = Get-TaskStateInfo $taskName
                                if (-not $stopped.available -or $stopped.state -ne 4) { break }
                                Start-Sleep -Milliseconds 500
                            }
                        }
                        break
                    }
                    Start-Sleep -Seconds 2
                }
                Invoke-Native { & schtasks.exe /Delete /TN $taskName /F 2>$null } | Out-Null
            }
            if ($null -ne $parsed) {
                return $parsed
            }
            if ([IO.File]::Exists($resultPath)) {
                try {
                    return ([IO.File]::ReadAllText($resultPath) | ConvertFrom-Json)
                }
                catch {
                    return $null
                }
            }
            return $null
        }
        """;

    private const string RegistryHelpers = """
        function Normalize-RegValue([string]$value) {
            if ($value -and $value.StartsWith('0x')) {
                return [Convert]::ToInt64($value.Substring(2), 16).ToString([Globalization.CultureInfo]::InvariantCulture)
            }
            return $value
        }

        function Get-RegValue([string]$hivePath, [string]$name) {
            $output = Invoke-Native { & reg.exe query $hivePath /v $name 2>$null }
            if ($LASTEXITCODE -ne 0 -or $null -eq $output) {
                return $null
            }
            $pattern = '^\s+' + [regex]::Escape($name) + '\s+(REG_[A-Z_]+)\s+(.*)$'
            foreach ($line in @($output)) {
                if ($line -match $pattern) {
                    return Normalize-RegValue $Matches[2].Trim()
                }
            }
            return $null
        }

        function Set-RegValue([string]$hivePath, [string]$name, [string]$type, [string]$value) {
            Invoke-Native { & reg.exe add $hivePath /v $name /t $type /d $value /f 2>$null } | Out-Null
            return ($LASTEXITCODE -eq 0)
        }
        """;

    private const string ServiceHelpers = """
        function Get-ServiceStartType([string]$serviceName) {
            $output = Invoke-Native { & sc.exe qc $serviceName 2>$null }
            if ($LASTEXITCODE -ne 0) {
                return $null
            }
            foreach ($line in @($output)) {
                if ($line -match 'START_TYPE\s*:\s*(\d+)') {
                    return [int]$Matches[1]
                }
            }
            return $null
        }

        function Set-ServiceStart([string]$serviceName, [int]$startValue) {
            $scValue = 'demand'
            if ($startValue -eq 0) { $scValue = 'boot' }
            elseif ($startValue -eq 1) { $scValue = 'system' }
            elseif ($startValue -eq 2) { $scValue = 'auto' }
            elseif ($startValue -eq 4) { $scValue = 'disabled' }
            Invoke-Native { & sc.exe config $serviceName start= $scValue 2>$null } | Out-Null
            $regPath = 'HKLM\SYSTEM\CurrentControlSet\Services\' + $serviceName
            Invoke-Native { & reg.exe add $regPath /v Start /t REG_DWORD /d $startValue /f 2>$null } | Out-Null
            return ($LASTEXITCODE -eq 0)
        }
        """;

    private const string DefenderHelpers = """
        function Invoke-DefenderSystemTask([string]$innerScript) {
            return Invoke-SystemTaskPhase $innerScript 'defender' 240
        }
        """;

    private const string AppxBody = """
        $inst=@(Get-AppxPackage -AllUsers); $prov=@(Get-AppxProvisionedPackage -Online)
        $all=@($data.allTargets); if($all.Count -eq 0){$all=@($data.targets)}
        $tSet=@{}; foreach($t in $all){$tSet["$t"]=$true}
        $pSet=@{}; foreach($n in @($data.protectedNames)){$pSet["$n"]=$true}
        $by=@{}; foreach($p in $inst){$k="$($p.Name)"; if(-not $by.ContainsKey($k)){$by[$k]=@()}; $by[$k]+=$p}
        function Dep-Names($p){@($p.Dependencies | Where-Object {$null -ne $_ -and $_.Name} | ForEach-Object {"$($_.Name)"})}
        $kept=@{}
        foreach($p in $inst){
         if($tSet.ContainsKey("$($p.Name)")){continue}
         $q=@(); foreach($d in (Dep-Names $p)){$q+=$d}
         for($i=0;$i -lt $q.Count;$i++){
          $c=$q[$i]; if($kept.ContainsKey($c)){continue}; $kept[$c]=$true
          if($by.ContainsKey($c)){foreach($x in @($by[$c])){foreach($dd in (Dep-Names $x)){if(-not $kept.ContainsKey($dd)){$q+=$dd}}}}
         }
        }
        $deps=@(); $dSet=@{}
        foreach($t in $all){
         if(-not $by.ContainsKey("$t")){continue}
         foreach($p in @($by["$t"])){foreach($d in (Dep-Names $p)){
          if($dSet.ContainsKey($d) -or $tSet.ContainsKey($d) -or $pSet.ContainsKey($d) -or $kept.ContainsKey($d)){continue}
          $dSet[$d]=$true; $deps+=$d
         }}
        }
        function Invoke-AppxRemoval($name,$instances,$provItems,$guardReason,$tag,$ptag){
         if($pSet.ContainsKey("$name")){Add-Skip $name 'protected-inner-guard'; return}
         $rem=@($instances | Where-Object {-not $_.IsFramework -and -not $_.IsResourcePackage -and -not $_.NonRemovable})
         foreach($pkg in @($instances | Where-Object {$_.IsFramework -or $_.IsResourcePackage -or $_.NonRemovable})){Add-Skip ($name + ' (' + $pkg.PackageFullName + ')') $guardReason}
         if($dryRun){
          foreach($pkg in $rem){Add-Change $name $pkg.PackageFullName 'absent' $tag}
          foreach($p in $provItems){Add-Change $name $p.PackageName 'absent' $ptag}
          return
         }
         foreach($pkg in $rem){
          try{Remove-AppxPackage -Package $pkg.PackageFullName -AllUsers -ErrorAction Stop; Add-Change $name $pkg.PackageFullName 'absent' $tag}
          catch{Add-Skip ($name + ' (' + $pkg.PackageFullName + ')') ($tag + '-failed: ' + $_.Exception.Message)}
         }
         foreach($p in $provItems){
          try{Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -ErrorAction Stop | Out-Null; Add-Change $name $p.PackageName 'absent' $ptag}
          catch{Add-Skip ($name + ' (provisioned)') ($ptag + '-failed: ' + $_.Exception.Message)}
         }
        }
        foreach($name in @($data.targets)){
         if($pSet.ContainsKey("$name")){Add-Skip $name 'protected'; continue}
         $ins=@($by["$name"]); $pv=@($prov | Where-Object {$_.DisplayName -eq $name})
         if($ins.Count -eq 0 -and $pv.Count -eq 0){Add-Skip $name 'not-installed'; continue}
         Invoke-AppxRemoval $name $ins $pv 'protected-package-kind' 'remove-appx' 'remove-provisioned'
        }
        foreach($dep in $deps){
         if($pSet.ContainsKey("$dep")){Add-Skip $dep 'dependency-protected'; continue}
         $ins=@($by["$dep"]); $pv=@($prov | Where-Object {$_.DisplayName -eq $dep})
         if($ins.Count -eq 0 -and $pv.Count -eq 0){continue}
         Invoke-AppxRemoval $dep $ins $pv 'dependency-protected-package-kind' 'remove-appx-dependency' 'remove-provisioned-dependency'
        }
        if($dryRun){$details=[pscustomobject]@{remaining=@();remainingProvisioned=@();remainingDependencies=@()}}
        else{
         $rn=@(Get-AppxPackage -AllUsers | Where-Object {$tSet.ContainsKey("$($_.Name)") -and -not $_.NonRemovable} | ForEach-Object {$_.Name})
         $rp=@(Get-AppxProvisionedPackage -Online | Where-Object {$_.DisplayName -in @($data.targets)} | ForEach-Object {$_.DisplayName})
         $rd=@(Get-AppxPackage -AllUsers | Where-Object {$deps -contains "$($_.Name)" -and -not $_.NonRemovable} | ForEach-Object {$_.Name})
         $details=[pscustomobject]@{remaining=@($rn);remainingProvisioned=@($rp);remainingDependencies=@($rd)}
         if($rn.Count -gt 0 -or $rp.Count -gt 0 -or $rd.Count -gt 0){$verified=$false}
        }
        """;

    private const string OptimizeBody = """
        foreach ($item in @($data.registryValues)) {
            $path = $item.hive + '\' + $item.key
            $current = Get-RegValue $path $item.name
            $desired = Normalize-RegValue ([string]$item.value)
            if ($null -ne $current -and $current -eq $desired) {
                Add-Skip ($path + ' :: ' + $item.name) 'already-set'
                continue
            }
            if ($dryRun) {
                Add-Change ($path + ' :: ' + $item.name) $current $desired 'set-registry'
                continue
            }
            if (-not (Set-RegValue $path $item.name $item.type ([string]$item.value))) {
                Add-Skip ($path + ' :: ' + $item.name) 'reg-add-failed'
                continue
            }
            $read = Get-RegValue $path $item.name
            if ($read -eq $desired) {
                Add-Change ($path + ' :: ' + $item.name) $current $desired 'set-registry'
            }
            else {
                $verified = $false
                Add-Skip ($path + ' :: ' + $item.name) ('read-back-mismatch: ' + $read)
            }
        }
        foreach ($item in @($data.scheduledTasks)) {
            $output = Invoke-Native { & schtasks.exe /Query /TN $item.path /XML 2>$null }
            if ($LASTEXITCODE -ne 0) {
                Add-Skip $item.path 'task-missing'
                continue
            }
            $xmlText = @($output) -join "`n"
            if ($xmlText -match '<Enabled>\s*false\s*</Enabled>') {
                Add-Skip $item.path 'already-disabled'
                continue
            }
            if ($dryRun) {
                Add-Change $item.path 'enabled' 'disabled' 'disable-task'
                continue
            }
            Invoke-Native { & schtasks.exe /Change /TN $item.path /DISABLE 2>$null } | Out-Null
            if ($LASTEXITCODE -ne 0) {
                Add-Skip $item.path 'schtasks-change-failed'
                continue
            }
            $output2 = Invoke-Native { & schtasks.exe /Query /TN $item.path /XML 2>$null }
            $xml2 = @($output2) -join "`n"
            if ($xml2 -match '<Enabled>\s*false\s*</Enabled>') {
                Add-Change $item.path 'enabled' 'disabled' 'disable-task'
            }
            else {
                $verified = $false
                Add-Skip $item.path 'read-back-mismatch'
            }
        }
        """;

    private const string DefenderRunBody = """
        $via = 'system-task'
        $innerResult = Invoke-DefenderSystemTask $null
        if ($null -eq $innerResult) {
            $via = 'admin-fallback'
            $innerPath = 'C:\ProgramData\DesktopOps\debloat\defender-phase.ps1'
            if ([IO.File]::Exists($innerPath)) {
                $innerOutput = @(& ([ScriptBlock]::Create([IO.File]::ReadAllText($innerPath))))
                if ($innerOutput.Count -gt 0) {
                    $innerResult = $innerOutput[$innerOutput.Count - 1]
                }
            }
        }
        if ($null -ne $innerResult) {
            foreach ($item in @($innerResult.changes)) { [void]$changes.Add($item) }
            foreach ($item in @($innerResult.skipped)) { [void]$skippedItems.Add($item) }
            foreach ($item in @($innerResult.errors)) { if ($null -ne $item) { [void]$errors.Add([string]$item) } }
            foreach ($item in @($innerResult.warnings)) { if ($null -ne $item) { [void]$warnings.Add([string]$item) } }
            $verified = [bool]$innerResult.verified
            $details = [pscustomobject]@{ via = $via }
        }
        else {
            $verified = $false
            Add-Skip 'defender' 'inner-result-missing'
            [void]$warnings.Add('inner-result-missing: defender')
            $details = [pscustomobject]@{ via = $via }
        }
        """;

    private const string DefenderInnerBody = """
        $tamper = $data.tamperProtection
        if ($null -eq $tamper) {
            Add-Skip 'tamperProtection' 'not-configured'
        }
        elseif (-not [bool]$tamper.allowAttempt) {
            Add-Skip 'tamperProtection' 'allow-attempt-false'
        }
        else {
            $tamperPath = $tamper.hive + '\' + $tamper.key
            $tamperDesired = Normalize-RegValue ([string]$tamper.value)
            $tamperCurrent = Get-RegValue $tamperPath $tamper.name
            if ($null -ne $tamperCurrent -and $tamperCurrent -eq $tamperDesired) {
                Add-Skip ($tamperPath + ' :: ' + $tamper.name) 'already-set'
            }
            elseif ($dryRun) {
                Add-Change ($tamperPath + ' :: ' + $tamper.name) $tamperCurrent $tamperDesired 'set-registry'
            }
            elseif (Set-RegValue $tamperPath $tamper.name $tamper.type ([string]$tamper.value)) {
                $tamperRead = Get-RegValue $tamperPath $tamper.name
                if ($tamperRead -eq $tamperDesired) {
                    Add-Change ($tamperPath + ' :: ' + $tamper.name) $tamperCurrent $tamperDesired 'set-registry'
                }
                else {
                    $verified = $false
                    Add-Skip ($tamperPath + ' :: ' + $tamper.name) ('read-back-mismatch: ' + $tamperRead)
                }
            }
            else {
                $verified = $false
                Add-Skip ($tamperPath + ' :: ' + $tamper.name) 'tamper-write-rejected'
            }
        }
        foreach ($item in @($data.policies)) {
            $path = $item.hive + '\' + $item.key
            $current = Get-RegValue $path $item.name
            $desired = Normalize-RegValue ([string]$item.value)
            if ($null -ne $current -and $current -eq $desired) {
                Add-Skip ($path + ' :: ' + $item.name) 'already-set'
                continue
            }
            if ($dryRun) {
                Add-Change ($path + ' :: ' + $item.name) $current $desired 'set-registry'
                continue
            }
            if (-not (Set-RegValue $path $item.name $item.type ([string]$item.value))) {
                Add-Skip ($path + ' :: ' + $item.name) 'reg-add-failed'
                continue
            }
            $read = Get-RegValue $path $item.name
            if ($read -eq $desired) {
                Add-Change ($path + ' :: ' + $item.name) $current $desired 'set-registry'
            }
            else {
                $verified = $false
                Add-Skip ($path + ' :: ' + $item.name) ('read-back-mismatch: ' + $read)
            }
        }
        $startupValues = @{ 'automatic' = 2; 'manual' = 3; 'disabled' = 4 }
        foreach ($item in @($data.services)) {
            $current = Get-ServiceStartType $item.name
            if ($null -eq $current) {
                if ($item.optional) {
                    Add-Skip $item.name 'service-missing (optional)'
                }
                else {
                    $verified = $false
                    Add-Skip $item.name 'service-missing'
                }
                continue
            }
            $startupKey = [string]$item.startup
            $desired = [int]($startupValues[$startupKey])
            if ($current -eq $desired) {
                Add-Skip $item.name 'already-configured'
                continue
            }
            if ($dryRun) {
                Add-Change $item.name ([string]$current) ([string]$desired) 'set-service-start'
                continue
            }
            [void](Set-ServiceStart $item.name $desired)
            $read = Get-ServiceStartType $item.name
            if ($read -eq $desired) {
                Add-Change $item.name ([string]$current) ([string]$desired) 'set-service-start'
            }
            else {
                $verified = $false
                Add-Skip $item.name ('read-back-mismatch: ' + $read)
            }
        }
        """;
}
