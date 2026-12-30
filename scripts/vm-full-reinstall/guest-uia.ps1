Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
$ErrorActionPreference = 'SilentlyContinue'
$cmd = Get-Content 'C:\dops\uia-cmd.txt' -Raw -Encoding UTF8
$parts = $cmd -split "`r?`n" | Where-Object { $_.Trim() }
$action = $parts[0].Trim()
$target = if ($parts.Length -gt 1) { $parts[1].Trim() } else { '' }
$value = if ($parts.Length -gt 2) { ($parts[2..($parts.Length - 1)] -join "`r`n") } else { '' }
$root = [System.Windows.Automation.AutomationElement]::RootElement
$wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
$app = $null
foreach ($w in $wins) { try { if ($w.Current.Name -match 'DesktopOps') { $app = $w; break } } catch { } }
$log = @('app=' + $(if ($app) { $app.Current.Name } else { 'none' }) + ' action=' + $action + ' target=' + $target)
if ($app -and $action -ne 'tree') {
  $all = $app.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
  $hit = $null
  if ($target -match '^Edit#(\d+)$') {
    $idx = [int]$Matches[1]; $edits = @()
    foreach ($e in $all) { try { if ($e.Current.ControlType -eq [System.Windows.Automation.ControlType]::Edit) { $edits += $e } } catch { } }
    if ($idx -lt $edits.Count) { $hit = $edits[$idx] }
  } elseif ($target -match '^Button#(\d+)$') {
    $idx = [int]$Matches[1]; $btns = @()
    foreach ($e in $all) { try { if ($e.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) { $btns += $e } } catch { } }
    if ($idx -lt $btns.Count) { $hit = $btns[$idx] }
  } else {
    foreach ($e in $all) { try { if ($e.Current.AutomationId -eq $target -or $e.Current.Name -eq $target) { $hit = $e; break } } catch { } }
  }
  if ($hit) {
    try {
      $p = $null
      if ($action -eq 'setvalue' -and $hit.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$p)) { $p.SetValue($value); $log += ('set=' + $value) }
      elseif ($action -eq 'invoke' -and $hit.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { $p.Invoke(); $log += 'invoked' }
      elseif ($action -eq 'expand' -and $hit.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p)) { $p.Expand(); $log += 'expanded' }
      elseif ($hit.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) { $p.Select(); $log += 'selected' }
      elseif ($hit.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$p)) { $p.Toggle(); $log += 'toggled' }
      elseif ($hit.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p)) { $p.Expand(); $log += 'expanded' }
      else { $hit.SetFocus(); $log += 'focused' }
    } catch { $log += ('ERR ' + $_.Exception.Message) }
  } else { $log += 'NOTFOUND' }
}
Start-Sleep -Seconds 2
$app = $null
foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) { try { if ($w.Current.Name -match 'DesktopOps') { $app = $w; break } } catch { } }
if ($app) {
  $log += ('WIN|' + $app.Current.Name)
  foreach ($e in $app.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
    try {
      $n = $e.Current.Name; $ct = $e.Current.ControlType.ProgrammaticName; $aid = $e.Current.AutomationId; $extra = ''
      if ($ct -eq 'ControlType.Edit') {
        $vp = $null
        if ($e.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$vp)) { $extra = '|val=' + $vp.Current.Value }
      }
      if ($n -or $aid) { $log += ('  ' + $ct + '|' + $aid + '|' + $n + $extra) }
    } catch { }
  }
}
[IO.File]::WriteAllLines('C:\dops\uia.txt', $log, (New-Object System.Text.UTF8Encoding($false)))
