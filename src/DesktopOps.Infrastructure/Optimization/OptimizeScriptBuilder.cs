using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>把优化清单选择编译为首登执行的 PowerShell 脚本（UTF-16LE Base64 命令）。</summary>
public static class OptimizeScriptBuilder
{
    /// <summary>单条 FirstLogonCommand 命令行的最大长度（Windows 上限 32767，留余量）。</summary>
    public const int MaxCommandLineLength = 30000;

    private const string EncodedCommandPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    private static readonly string Prelude = """
# DesktopOps system optimization (catalog: manifests/optimize; sources: Dism++ MIT data, 小鱼儿yr walkthrough, Windows11轻松设置 port)
$ErrorActionPreference = 'Continue'
$optLogDir = 'C:\ProgramData\DesktopOps\optimize'
New-Item -ItemType Directory -Force -Path $optLogDir | Out-Null
$optLog = Join-Path $optLogDir 'first-logon.log'
$optNotifyFile = Join-Path $optLogDir 'explorer.flag'
$optNotify = $false
function Opt-Log([string]$m) {
  try { Add-Content -Path $optLog -Value ((Get-Date).ToString('s') + ' ' + $m) } catch { }
}
function Opt-Hive([string]$h) {
  switch ($h) {
    'HKLM' { [Microsoft.Win32.RegistryHive]::LocalMachine }
    'HKCU' { [Microsoft.Win32.RegistryHive]::CurrentUser }
    'HKU' { [Microsoft.Win32.RegistryHive]::Users }
    'HKCR' { [Microsoft.Win32.RegistryHive]::ClassesRoot }
    default { $null }
  }
}
function Opt-View([bool]$x86) {
  if ($x86) { [Microsoft.Win32.RegistryView]::Registry32 } else { [Microsoft.Win32.RegistryView]::Registry64 }
}
function Opt-Open([string]$h, [string]$k, [bool]$x86, [bool]$w) {
  try {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey((Opt-Hive $h), (Opt-View $x86))
    if ($w) { $base.CreateSubKey($k) } else { $base.OpenSubKey($k) }
  } catch { $null }
}
function Remove-OptKey([string]$h, [string]$k, [bool]$x86) {
  try {
    $i = $k.LastIndexOf('\')
    $parentPath = ''
    $leaf = $k
    if ($i -ge 0) { $parentPath = $k.Substring(0, $i); $leaf = $k.Substring($i + 1) }
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey((Opt-Hive $h), (Opt-View $x86))
    $parent = if ($parentPath -eq '') { $base } else { $base.OpenSubKey($parentPath, $true) }
    if ($null -ne $parent -and ($parent.GetSubKeyNames() -contains $leaf)) {
      $parent.DeleteSubKeyTree($leaf, $false)
      return $true
    }
    return $false
  } catch { return $false }
}
function Copy-OptTree($src, $dst) {
  foreach ($n in $src.GetValueNames()) { $dst.SetValue($n, $src.GetValue($n), $src.GetValueKind($n)) }
  foreach ($s in $src.GetSubKeyNames()) { Copy-OptTree ($src.OpenSubKey($s)) ($dst.CreateSubKey($s)) }
}
function Move-OptKey([string]$h, [string]$k, [string]$nh, [string]$nk, [bool]$x86) {
  $src = Opt-Open $h $k $x86 $false
  if ($null -eq $src) { return }
  $dst = Opt-Open $nh $nk $x86 $true
  if ($null -eq $dst) { $src.Close(); throw 'open target key failed' }
  Copy-OptTree $src $dst
  $dst.Close()
  $src.Close()
  if (-not (Remove-OptKey $h $k $x86)) { throw 'remove source key failed' }
}
function Test-OptOs([string]$c, [string]$v) {
  try {
    $cur = [System.Environment]::OSVersion.Version
    $p = @($v.Split('.') | ForEach-Object { [int]$_ })
    $a = @($cur.Major, $cur.Minor, $cur.Build, $cur.Revision)
    $r = 0
    for ($i = 0; $i -lt $p.Count; $i++) {
      if ($a[$i] -lt $p[$i]) { $r = -1; break }
      if ($a[$i] -gt $p[$i]) { $r = 1; break }
    }
    switch ($c) {
      '<' { return ($r -lt 0) }
      '<=' { return ($r -le 0) }
      '>' { return ($r -gt 0) }
      '>=' { return ($r -ge 0) }
      '<>' { return ($r -ne 0) }
      default { return ($r -eq 0) }
    }
  } catch { return $false }
}
function Opt-Num([string]$s) {
  if ($s.StartsWith('0x', [System.StringComparison]::OrdinalIgnoreCase)) { return [Convert]::ToUInt64($s.Substring(2), 16) }
  if ($s -match '^[0-9]+$') { return [uint64]$s }
  return [Convert]::ToUInt64($s, 16)
}
function Opt-MaskValue([long]$cur, [string]$mask, [string]$op) {
  $m = [long][Convert]::ToUInt32($mask, 16)
  $u = [uint32]($cur -band 4294967295L)
  $bits = if ($op -eq '|') { $u -bor $m } else { $u -band $m }
  [BitConverter]::ToInt32([BitConverter]::GetBytes([uint32]($bits -band 4294967295L)), 0)
}
function Test-OptReg($h, $k, $n, $t, $d, $c, $x86) {
  try {
    $key = Opt-Open $h $k $x86 $false
    if ($null -eq $key) { return $false }
    if ($null -eq $n) { return $true }
    if (-not ($key.GetValueNames() -contains $n)) { return $false }
    if ([string]::IsNullOrEmpty($t)) { return $true }
    if ($null -eq $d) {
      $kind = $key.GetValueKind($n).ToString()
      switch ($t) {
        'REG_DWORD' { return ($kind -eq 'DWord') }
        'REG_QWORD' { return ($kind -eq 'QWord') }
        'REG_BINARY' { return ($kind -eq 'Binary') }
        'REG_SZ' { return ($kind -eq 'String') }
        'REG_EXPAND_SZ' { return ($kind -eq 'ExpandString') }
        default { return $false }
      }
    }
    $v = $key.GetValue($n)
    if ($c -eq 'N==') { return (([string]$v).StartsWith($d, [System.StringComparison]::OrdinalIgnoreCase)) }
    switch ($t) {
      'REG_DWORD' {
        if ($c -eq '&') { $m = [Convert]::ToUInt32($d, 16); return (([long]$v -band $m) -eq $m) }
        return ([long]$v -eq [long](Opt-Num $d))
      }
      'REG_QWORD' { return ([long]$v -eq [long](Opt-Num $d)) }
      'REG_BINARY' { return ((($v | ForEach-Object { $_.ToString('x2') }) -join '') -eq $d.ToLowerInvariant()) }
      default { return ([string]$v -eq $d) }
    }
  } catch { return $false }
}
function Test-OptSvc([string]$n, [string]$t) {
  try {
    $key = Opt-Open 'HKLM' ('SYSTEM\CurrentControlSet\Services\' + $n) $false $false
    if ($null -eq $key) { return $false }
    if ([string]::IsNullOrEmpty($t)) { return $true }
    return ([long]$key.GetValue('Start', -1) -eq [long]$t)
  } catch { return $false }
}
""";

    private const string NotifyFooter = """

if ($optNotify) { New-Item -ItemType File -Force -Path $optNotifyFile | Out-Null }
Opt-Log 'chunk done'
""";

    private const string FinalFooter = """

if ($optNotify) { New-Item -ItemType File -Force -Path $optNotifyFile | Out-Null }
if (Test-Path $optNotifyFile) {
  Remove-Item -Path $optNotifyFile -Force -ErrorAction SilentlyContinue
  Opt-Log 'refreshing explorer'
  Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
}
Opt-Log 'all done'
""";

    /// <summary>生成首登命令（按命令行长度上限自动分批）；没有任何选择时返回空列表。</summary>
    /// <param name="catalog">已校验清单。</param>
    /// <param name="selection">用户选择。</param>
    /// <param name="stepPrefix">命令描述前缀（如 dismpp）。</param>
    /// <returns>首登命令列表。</returns>
    public static IReadOnlyList<FirstLogonCommandSpec> BuildFirstLogonCommands(
        OptimizeCatalog catalog,
        OptimizeCatalogSelection selection,
        string stepPrefix)
        => BuildFirstLogonCommands([catalog], selection, stepPrefix, null);

    /// <summary>生成首登命令（多清单合并；按命令行长度上限自动分批）；没有任何选择时返回空列表。</summary>
    /// <param name="catalogs">已校验清单列表。</param>
    /// <param name="selection">用户选择。</param>
    /// <param name="stepPrefix">命令描述前缀（如 optimize）。</param>
    /// <returns>首登命令列表。</returns>
    public static IReadOnlyList<FirstLogonCommandSpec> BuildFirstLogonCommands(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeCatalogSelection selection,
        string stepPrefix)
        => BuildFirstLogonCommands(catalogs, selection, stepPrefix, null);

    /// <summary>生成首登命令（可应用组策略等价映射）；没有任何选择时返回空列表。</summary>
    /// <param name="catalogs">已校验清单列表。</param>
    /// <param name="selection">用户选择。</param>
    /// <param name="stepPrefix">命令描述前缀（如 optimize）。</param>
    /// <param name="gpoMap">组策略等价映射；null 表示保持清单原样。</param>
    /// <returns>首登命令列表。</returns>
    public static IReadOnlyList<FirstLogonCommandSpec> BuildFirstLogonCommands(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeCatalogSelection selection,
        string stepPrefix,
        OptimizeGpoMap? gpoMap)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepPrefix);
        var blocks = ResolveBlocks(catalogs, selection);
        if (blocks.Count == 0)
        {
            return [];
        }

        var scripts = Chunk(RenderChunkBlocks(blocks, gpoMap));
        var commands = new List<FirstLogonCommandSpec>(scripts.Count);
        for (var i = 0; i < scripts.Count; i++)
        {
            commands.Add(new FirstLogonCommandSpec(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DesktopOps optimize {stepPrefix} {i + 1}/{scripts.Count}"),
                EncodedCommandPrefix + Convert.ToBase64String(Encoding.Unicode.GetBytes(scripts[i]))));
        }

        return commands;
    }

    /// <summary>生成单个不分批的脚本全文（供预览与测试；实际注入使用 BuildFirstLogonCommands）。</summary>
    /// <param name="catalog">已校验清单。</param>
    /// <param name="selection">用户选择。</param>
    /// <param name="tag">日志标签。</param>
    /// <returns>PowerShell 脚本全文。</returns>
    public static string BuildScript(
        OptimizeCatalog catalog,
        OptimizeCatalogSelection selection,
        string tag)
        => BuildScript([catalog], selection, tag, null);

    /// <summary>生成单个不分批的脚本全文（多清单合并；供预览与测试）。</summary>
    /// <param name="catalogs">已校验清单列表。</param>
    /// <param name="selection">用户选择。</param>
    /// <param name="tag">日志标签。</param>
    /// <returns>PowerShell 脚本全文。</returns>
    public static string BuildScript(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeCatalogSelection selection,
        string tag)
        => BuildScript(catalogs, selection, tag, null);

    /// <summary>生成单个不分批的脚本全文（可应用组策略等价映射；供预览与测试）。</summary>
    /// <param name="catalogs">已校验清单列表。</param>
    /// <param name="selection">用户选择。</param>
    /// <param name="tag">日志标签。</param>
    /// <param name="gpoMap">组策略等价映射；null 表示保持清单原样。</param>
    /// <returns>PowerShell 脚本全文。</returns>
    public static string BuildScript(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeCatalogSelection selection,
        string tag,
        OptimizeGpoMap? gpoMap)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var builder = new StringBuilder();
        builder.Append(Prelude).Append('\n');
        builder.Append("# tag: ").Append(tag).Append('\n');
        foreach (var block in ResolveBlocks(catalogs, selection))
        {
            builder.Append(RenderBlock(block, gpoMap)).Append('\n');
        }

        builder.Append(FinalFooter);
        return builder.ToString();
    }

    private static List<(OptimizeItem Item, string? OptionId, List<OptimizeOperation> Operations, bool Notify)> ResolveBlocks(
        IReadOnlyList<OptimizeCatalog> catalogs,
        OptimizeCatalogSelection selection)
    {
        var items = new Dictionary<string, OptimizeItem>(StringComparer.Ordinal);
        foreach (var catalog in catalogs)
        {
            foreach (var item in catalog.AllItems())
            {
                items[item.Id!] = item;
            }
        }

        foreach (var id in selection.EnabledItems)
        {
            if (!items.TryGetValue(id, out var known) || !string.Equals(known.Kind, "checkbox", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"优化选择引用了未知或非 checkbox 条目：{id}");
            }
        }

        foreach (var (id, optionId) in selection.ComboOptions)
        {
            if (!items.TryGetValue(id, out var known) || !string.Equals(known.Kind, "combo", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"优化选择引用了未知或非 combo 条目：{id}");
            }

            if (!known.Options.Any(option => string.Equals(option.Id, optionId, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"优化选择引用了不存在的选项：{id}/{optionId}");
            }
        }

        var blocks = new List<(OptimizeItem, string?, List<OptimizeOperation>, bool)>();
        foreach (var catalog in catalogs)
        foreach (var item in catalog.AllItems())
        {
            if (string.Equals(item.Kind, "checkbox", StringComparison.Ordinal)
                && selection.EnabledItems.Contains(item.Id!, StringComparer.Ordinal))
            {
                blocks.Add((item, null, item.Operations, item.NotifyExplorer));
                continue;
            }

            if (string.Equals(item.Kind, "combo", StringComparison.Ordinal)
                && selection.ComboOptions.TryGetValue(item.Id!, out var optionId))
            {
                var option = item.Options.First(
                    candidate => string.Equals(candidate.Id, optionId, StringComparison.Ordinal));
                blocks.Add((item, optionId, option.Operations, option.NotifyExplorer));
            }
        }

        return blocks;
    }

    private static string RenderBlock(
        (OptimizeItem Item, string? OptionId, List<OptimizeOperation> Operations, bool Notify) block,
        OptimizeGpoMap? gpoMap)
    {
        var resolution = gpoMap?.Resolve(block.Operations);
        var operations = resolution?.EffectiveOperations ?? block.Operations;
        return RenderBlockCore(block, operations, 0, operations.Count, GpoNote(resolution));
    }

    private static string? GpoNote(OptimizeGpoResolution? resolution)
        => resolution is { AppliedEntries.Count: > 0 }
            ? string.Join(",", resolution.AppliedEntries.Select(entry => entry.Id))
            : null;

    /// <summary>
    /// 把清单渲染为可放入单个首登命令的块；单个条目的完整脚本超长时按操作拆分，
    /// 保证任何条目都不会产生超过命令行上限的 EncodedCommand。
    /// </summary>
    private static List<string> RenderChunkBlocks(
        List<(OptimizeItem Item, string? OptionId, List<OptimizeOperation> Operations, bool Notify)> blocks,
        OptimizeGpoMap? gpoMap)
    {
        var rendered = new List<string>();
        foreach (var block in blocks)
        {
            var full = RenderBlock(block, gpoMap);
            if (FitsInChunk(full))
            {
                rendered.Add(full);
                continue;
            }

            var resolution = gpoMap?.Resolve(block.Operations);
            var operations = resolution?.EffectiveOperations ?? block.Operations;
            var id = block.OptionId is null ? block.Item.Id! : block.Item.Id + "/" + block.OptionId;
            var note = GpoNote(resolution);
            var start = 0;
            while (start < operations.Count)
            {
                var part = RenderBlockCore(block, operations, start, start + 1, start == 0 ? note : null);
                if (!FitsInChunk(part))
                {
                    throw new InvalidOperationException(
                        $"优化条目 {id} 的第 {start + 1} 条操作渲染后仍超过单条命令行上限（{MaxCommandLineLength} 字符），无法拆分。");
                }

                var end = start + 1;
                while (end < operations.Count)
                {
                    var candidate = RenderBlockCore(block, operations, start, end + 1, start == 0 ? note : null);
                    if (!FitsInChunk(candidate))
                    {
                        break;
                    }

                    end++;
                }

                rendered.Add(RenderBlockCore(block, operations, start, end, start == 0 ? note : null));
                start = end;
            }
        }

        return rendered;
    }

    private static bool FitsInChunk(string renderedBlock)
        => CommandLineLength(Prelude + "\n" + renderedBlock + NotifyFooter) <= MaxCommandLineLength - 1500;

    private static string RenderBlockCore(
        (OptimizeItem Item, string? OptionId, List<OptimizeOperation> Operations, bool Notify) block,
        IReadOnlyList<OptimizeOperation> operations,
        int start,
        int end,
        string? gpoNote)
    {
        var builder = new StringBuilder();
        var id = block.OptionId is null ? block.Item.Id! : block.Item.Id + "/" + block.OptionId;
        builder.Append("# ").Append(id).Append('\n');
        if (gpoNote is not null)
        {
            builder.Append("# gpo: ").Append(gpoNote.Replace(",", ", ", StringComparison.Ordinal)).Append('\n');
        }

        var guard = block.Item.Condition is null ? null : EmitCondition(block.Item.Condition);
        if (guard is not null)
        {
            builder.Append("if (").Append(guard).Append(") {\n");
        }

        var innerIndent = guard is null ? string.Empty : "  ";
        builder.Append(innerIndent).Append("$optFail = 0\n");
        for (var i = start; i < end; i++)
        {
            builder.Append(innerIndent).Append("try {\n");
            foreach (var line in RenderOperation(operations[i], id))
            {
                builder.Append(innerIndent).Append("  ").Append(line).Append('\n');
            }

            builder.Append(innerIndent).Append("} catch {\n")
                .Append(innerIndent).Append("  $optFail++\n")
                .Append(innerIndent).Append("  Opt-Log (").Append(Ps("[" + id + "] op" + (i + 1).ToString(CultureInfo.InvariantCulture) + " failed: ")).Append(" + $_.Exception.Message)\n")
                .Append(innerIndent).Append("}\n");
        }

        if (gpoNote is not null)
        {
            builder.Append(innerIndent).Append("Opt-Log ").Append(Ps(id + " gpo=" + gpoNote)).Append('\n');
        }

        builder.Append(innerIndent).Append("if ($optFail -eq 0) {\n")
            .Append(innerIndent).Append("  Opt-Log ").Append(Ps(id + " applied")).Append('\n')
            .Append(innerIndent).Append("} else {\n")
            .Append(innerIndent).Append("  Opt-Log (").Append(Ps("[" + id + "] failed: ")).Append(" + $optFail + ' operation(s)')\n")
            .Append(innerIndent).Append("}\n");
        if (block.Notify)
        {
            builder.Append(innerIndent).Append("$optNotify = $true\n");
        }

        if (guard is not null)
        {
            builder.Append("} else {\n")
                .Append("  Opt-Log ").Append(Ps(id + " skipped (not applicable)")).Append('\n')
                .Append("}\n");
        }

        return builder.ToString();
    }

    private static IEnumerable<string> RenderOperation(OptimizeOperation operation, string itemId)
    {
        switch (operation.Kind)
        {
            case "regWrite" when operation.Operator is not null:
            {
                var x86 = operation.X86View ? "$true" : "$false";
                yield return "$k = Opt-Open " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " " + x86 + " $true";
                yield return "if ($null -eq $k) { throw 'open key failed' }";
                yield return "$k.SetValue("
                    + Ps(operation.Name!) + ", (Opt-MaskValue ([long]$k.GetValue(" + Ps(operation.Name!)
                    + ", 0)) " + Ps(operation.Data!) + " " + Ps(operation.Operator!) + "), "
                    + "[Microsoft.Win32.RegistryValueKind]::DWord); $k.Close()";
                break;
            }

            case "regWrite":
            {
                var x86 = operation.X86View ? "$true" : "$false";
                yield return "$k = Opt-Open " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " " + x86 + " $true";
                yield return "if ($null -eq $k) { throw 'open key failed' }";
                yield return "$k.SetValue("
                    + Ps(operation.Name!) + ", " + RenderValue(operation) + ", "
                    + "[Microsoft.Win32.RegistryValueKind]::" + RenderKind(operation.Type!) + "); $k.Close()";
                break;
            }

            case "regDelete" when operation.Name is not null:
            {
                var x86 = operation.X86View ? "$true" : "$false";
                yield return "$k = Opt-Open " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " " + x86 + " $true";
                yield return "if ($null -ne $k) { if ($k.GetValueNames() -contains " + Ps(operation.Name)
                    + ") { $k.DeleteValue(" + Ps(operation.Name) + ", $false) }; $k.Close() }";
                break;
            }

            case "regDelete":
                yield return "Remove-OptKey " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " "
                    + (operation.X86View ? "$true" : "$false") + " | Out-Null";
                break;

            case "regMove" when operation.Name is not null:
            {
                var x86 = operation.X86View ? "$true" : "$false";
                yield return "$mvRo = Opt-Open " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " " + x86 + " $false";
                yield return "if ($null -ne $mvRo -and ($mvRo.GetValueNames() -contains " + Ps(operation.Name) + ")) {";
                yield return "  $mvRo.Close()";
                yield return "  $mv = Opt-Open " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " " + x86 + " $true";
                yield return "  if ($null -eq $mv) { throw 'open source key failed' }";
                yield return "  $mvVal = $mv.GetValue(" + Ps(operation.Name) + "); $mvKind = $mv.GetValueKind(" + Ps(operation.Name) + ")";
                yield return "  $mvDst = Opt-Open " + Ps(operation.NewHive!) + " " + Ps(operation.NewKey!) + " " + x86 + " $true";
                yield return "  if ($null -eq $mvDst) { $mv.Close(); throw 'open target key failed' }";
                yield return "  $mvDst.SetValue(" + Ps(operation.NewName!)
                    + ", $mvVal, $mvKind); $mvDst.Close(); $mv.DeleteValue(" + Ps(operation.Name) + ", $false)";
                yield return "  $mv.Close()";
                yield return "} elseif ($null -ne $mvRo) { $mvRo.Close() }";
                break;
            }

            case "regMove":
                yield return "Move-OptKey " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " "
                    + Ps(operation.NewHive!) + " " + Ps(operation.NewKey!) + " "
                    + (operation.X86View ? "$true" : "$false");
                break;

            case "serviceStart":
                yield return "$svc = Opt-Open 'HKLM' " + Ps("SYSTEM\\CurrentControlSet\\Services\\" + operation.Service)
                    + " $false $true";
                yield return "if ($null -eq $svc) { throw 'open service key failed' }";
                yield return "$svc.SetValue('Start', "
                    + operation.StartType!.Value.ToString(CultureInfo.InvariantCulture)
                    + ", [Microsoft.Win32.RegistryValueKind]::DWord); $svc.Close()";
                break;

            case "hibernate":
                yield return "& \"$env:SystemRoot\\System32\\powercfg.exe\" -hibernate "
                    + (operation.Enabled == true ? "on" : "off") + " | Out-Null";
                yield return "if ($LASTEXITCODE -ne 0) { throw ('powercfg exit=' + $LASTEXITCODE) }";
                break;

            case "wfpNetworkEvents":
                yield return "& \"$env:SystemRoot\\System32\\netsh.exe\" wfp set options netevents="
                    + (operation.Enabled == true ? "on" : "off") + " | Out-Null";
                yield return "if ($LASTEXITCODE -ne 0) { throw ('netsh exit=' + $LASTEXITCODE) }";
                break;

            case "command":
            {
                var tokens = OptimizeCatalogLoader.SplitCommand(operation.Command!);
                var exe = "$env:SystemRoot\\System32\\" + tokens[0].ToLowerInvariant() + ".exe";
                var arguments = tokens.Count > 1
                    ? " " + string.Join(" ", tokens.Skip(1).Select(Ps))
                    : string.Empty;
                yield return "& \"" + exe + "\"" + arguments + " 2>&1 | Out-Null";
                yield return "$optExit = $LASTEXITCODE";
                yield return "Opt-Log (" + Ps(operation.Command + " exit=") + " + $optExit)";
                yield return "if ($optExit -ne 0) { throw ('command exit=' + $optExit) }";
                break;
            }

            case "regBitSet":
            {
                var x86 = operation.X86View ? "$true" : "$false";
                var index = operation.ByteIndex!.Value.ToString(CultureInfo.InvariantCulture);
                var set = operation.Enabled == true;
                var mutation = set
                    ? "$bin[" + index + "] = [byte]($bin[" + index + "] -bor (1 -shl " + operation.Bit!.Value.ToString(CultureInfo.InvariantCulture) + "))"
                    : "$bin[" + index + "] = [byte]($bin[" + index + "] -band (-bnot (1 -shl " + operation.Bit!.Value.ToString(CultureInfo.InvariantCulture) + ")))";
                yield return "$k = Opt-Open " + Ps(operation.Hive!) + " " + Ps(operation.Key!) + " " + x86 + " $true";
                yield return "if ($null -eq $k) { throw 'open key failed' }";
                yield return "if (-not ($k.GetValueNames() -contains " + Ps(operation.Name!)
                    + ")) { $k.Close(); throw 'regBitSet value missing' }";
                yield return "$bin = [byte[]]$k.GetValue(" + Ps(operation.Name!) + ")";
                yield return "if ($bin.Length -le " + index + ") { $k.Close(); throw 'regBitSet value too short' }";
                yield return mutation + "; $k.SetValue(" + Ps(operation.Name!)
                    + ", $bin, [Microsoft.Win32.RegistryValueKind]::Binary); $k.Close()";
                break;
            }

            default:
                throw new InvalidOperationException("未知操作类型：" + operation.Kind);
        }
    }

    private static string RenderKind(string type) => type switch
    {
        "REG_SZ" => "String",
        "REG_EXPAND_SZ" => "ExpandString",
        "REG_DWORD" => "DWord",
        "REG_QWORD" => "QWord",
        "REG_BINARY" => "Binary",
        _ => throw new InvalidOperationException("未知注册表类型：" + type)
    };

    private static string RenderValue(OptimizeOperation operation)
    {
        switch (operation.Type)
        {
            case "REG_DWORD":
            {
                var number = ParseUnsigned(operation.Data!);
                return unchecked((int)number).ToString(CultureInfo.InvariantCulture);
            }

            case "REG_QWORD":
                return unchecked((long)ParseUnsigned(operation.Data!)).ToString(CultureInfo.InvariantCulture);

            case "REG_BINARY":
            {
                var data = operation.Data!;
                if (data.Length == 0)
                {
                    return "[byte[]]@()";
                }

                return "[Convert]::FromBase64String('" + Convert.ToBase64String(Convert.FromHexString(data)) + "')";
            }

            default:
                return Ps(operation.Data!);
        }
    }

    private static ulong ParseUnsigned(string value)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.Parse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        // 与加载器一致：纯数字按十进制，含字母按十六进制（Dism++ 约定）。
        return value.All(char.IsAsciiDigit)
            ? ulong.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture)
            : ulong.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static string EmitCondition(OptimizeCondition condition) => condition.Kind switch
    {
        "and" => "(" + string.Join(" -and ", condition.Children.Select(EmitCondition)) + ")",
        "or" => "(" + string.Join(" -or ", condition.Children.Select(EmitCondition)) + ")",
        "not" => "(-not " + EmitCondition(condition.Children[0]) + ")",
        "os" => "(Test-OptOs " + Ps(condition.Op ?? string.Empty) + " " + Ps(condition.Version!) + ")",
        "arch" => condition.Arch == "x64"
            ? "([Environment]::Is64BitOperatingSystem)"
            : "(-not [Environment]::Is64BitOperatingSystem)",
        "reg" => "(Test-OptReg " + Ps(condition.Hive!) + " " + Ps(condition.Key!) + " "
            + (condition.Name is null ? "$null" : Ps(condition.Name)) + " "
            + (condition.Type is null ? "''" : Ps(condition.Type)) + " "
            + (condition.Data is null ? "$null" : Ps(condition.Data)) + " "
            + (string.IsNullOrEmpty(condition.Compare) ? "''" : Ps(condition.Compare)) + " "
            + (condition.X86View ? "$true" : "$false") + ")",
        "file" => "(Test-Path ([Environment]::ExpandEnvironmentVariables(" + Ps(condition.Path!) + ")))",
        "service" => "(Test-OptSvc " + Ps(condition.Service!) + " "
            + (condition.StartType.HasValue
                ? condition.StartType.Value.ToString(CultureInfo.InvariantCulture)
                : "''") + ")",
        "never" => "($false)",
        _ => throw new InvalidOperationException("未知条件类型：" + condition.Kind)
    };

    private static string Ps(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static List<string> Chunk(List<string> blocks)
    {
        var capacity = MaxCommandLineLength - 1500;
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var block in blocks)
        {
            if (current.Length > 0)
            {
                var candidate = Prelude + "\n" + current + block + NotifyFooter;
                if (CommandLineLength(candidate) > capacity)
                {
                    chunks.Add(Prelude + "\n" + current + NotifyFooter);
                    current.Clear();
                }
            }

            current.Append(block).Append('\n');
        }

        if (current.Length > 0)
        {
            chunks.Add(Prelude + "\n" + current + FinalFooter);
        }

        return chunks;
    }

    private static int CommandLineLength(string script)
        => EncodedCommandPrefix.Length
            + 4 * ((Encoding.Unicode.GetByteCount(script) + 2) / 3);
}
