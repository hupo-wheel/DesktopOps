using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;

namespace DesktopOps.Infrastructure.Oem;

/// <summary>把 OEM 品牌清单编译为首登执行的 PowerShell 脚本（UTF-16LE Base64 命令；品牌数据与位图均分段内联）。</summary>
public static class OemScriptBuilder
{
    /// <summary>单条 FirstLogonCommand 命令行的最大长度（Windows 上限 32767，留余量）。</summary>
    public const int MaxCommandLineLength = 30000;

    private const string EncodedCommandPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    private const string OemDirLiteral = "'C:\\ProgramData\\DesktopOps\\oem'";

    /// <summary>数据分段的明文字符预算；UTF-16 Base64 约放大 2.67 倍，编码后仍远低于命令行上限。</summary>
    private const int DataChunkChars = 8000;

    /// <summary>位图分段的原始字节数（base64 约 10000 字符，经 UTF-16 EncodedCommand 放大后仍远低于命令行上限）。</summary>
    private const int LogoChunkBytes = 7500;

    /// <summary>生成首登命令：品牌规则/信息与位图数据分段落盘，探测脚本按 SMBIOS 匹配并写 OEMInformation。</summary>
    /// <param name="manifest">已校验 OEM 清单。</param>
    /// <param name="assetsOemDirectory">用户自备位图根目录（assets/oem；可为 null，表示不注入位图）。</param>
    /// <param name="stepPrefix">命令描述前缀（如 oem）。</param>
    /// <returns>首登命令列表。</returns>
    public static IReadOnlyList<FirstLogonCommandSpec> BuildFirstLogonCommands(
        OemBrandManifest manifest,
        string? assetsOemDirectory,
        string stepPrefix)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepPrefix);
        var scripts = new List<string>();
        scripts.AddRange(RenderDataChunks("rules.json", BuildRulesJson(manifest.Brands)));
        scripts.AddRange(RenderDataChunks("info.json", BuildInfoJson(manifest.Brands)));
        scripts.Add(RenderDetectScript());
        var logoBrands = new List<(OemBrand Brand, byte[] Bytes)>();
        if (!string.IsNullOrWhiteSpace(assetsOemDirectory) && Directory.Exists(assetsOemDirectory))
        {
            foreach (var brand in manifest.Brands)
            {
                if (brand.Logo is null)
                {
                    continue;
                }

                var path = Path.Combine(assetsOemDirectory, brand.Logo.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path))
                {
                    logoBrands.Add((brand, File.ReadAllBytes(path)));
                }
            }

            foreach (var (brand, bytes) in logoBrands)
            {
                var payload = Convert.ToBase64String(bytes);
                var chunkChars = LogoChunkBytes / 3 * 4;
                for (var offset = 0; offset < payload.Length; offset += chunkChars)
                {
                    var chunk = payload.Substring(offset, Math.Min(chunkChars, payload.Length - offset));
                    scripts.Add(RenderLogoChunkScript(brand.Id!, chunk));
                }

                scripts.Add(RenderLogoFinalizeScript(brand.Id!));
            }
        }

        var commands = new List<FirstLogonCommandSpec>(scripts.Count);
        for (var i = 0; i < scripts.Count; i++)
        {
            commands.Add(new FirstLogonCommandSpec(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DesktopOps oem {stepPrefix} {i + 1}/{scripts.Count}"),
                EncodedCommandPrefix + Convert.ToBase64String(Encoding.Unicode.GetBytes(scripts[i]))));
        }

        return commands;
    }

    private static IEnumerable<string> RenderDataChunks(string fileName, string json)
    {
        var first = true;
        for (var offset = 0; offset < json.Length; offset += DataChunkChars)
        {
            var chunk = json.Substring(offset, Math.Min(DataChunkChars, json.Length - offset));
            var builder = new StringBuilder(256 + chunk.Length);
            builder.AppendLine("# DesktopOps OEM data chunk (" + fileName + ")");
            builder.AppendLine("$oemDir = " + OemDirLiteral);
            builder.AppendLine("New-Item -ItemType Directory -Force -Path $oemDir | Out-Null");
            builder.AppendLine(
                (first ? "Set-Content" : "Add-Content")
                + " -Path (Join-Path $oemDir " + Ps(fileName) + ") -Value " + Ps(chunk)
                + " -NoNewline -Encoding UTF8");
            yield return builder.ToString();
            first = false;
        }
    }

    private static string RenderDetectScript()
    {
        var builder = new StringBuilder();
        builder.AppendLine("# DesktopOps OEM brand injection (SMBIOS detect -> OEMInformation)");
        builder.AppendLine("$ErrorActionPreference = 'Continue'");
        builder.AppendLine("$oemDir = " + OemDirLiteral);
        builder.AppendLine("New-Item -ItemType Directory -Force -Path $oemDir | Out-Null");
        builder.AppendLine("function Oem-Log([string]$m) { $t = [string]$m; $t = $t -replace '(?<=://)[^/\\s:@]+:[^/\\s@]+@', '<redacted>@'; $t = $t -replace '(?i)\\b(password|passwd|pwd|token|secret|api[_-]?key|authorization)(\\s*[=:]\\s*)(\"(?:\\\\.|[^\"\\\\])*\"|[^\\s;,}\\]]+)', '$1$2<redacted>'; $t = $t -replace '(?i)(?<!\\S)(--?(?:password|passwd|pwd|token|secret|api-key|apikey))\\s+(\"[^\"]*\"|[^\\s]+)', '$1 <redacted>'; try { [IO.File]::AppendAllText((Join-Path $oemDir 'oem.log'), ((Get-Date).ToString('s') + ' ' + $t) + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false))) } catch { [Console]::Error.WriteLine('log-write-failed: oem') } }");
        builder.AppendLine("$mfr = ''; $bbm = ''; $prod = ''");
        builder.AppendLine("try { $cs = Get-CimInstance Win32_ComputerSystem -ErrorAction Stop; $mfr = [string]$cs.Manufacturer; $prod = [string]$cs.Model } catch { Oem-Log ('detect computer system failed: ' + $_.Exception.Message) }");
        builder.AppendLine("try { $bb = Get-CimInstance Win32_BaseBoard -ErrorAction Stop; $bbm = [string]$bb.Manufacturer } catch { Oem-Log ('detect baseboard failed: ' + $_.Exception.Message) }");
        builder.AppendLine("$probe = $mfr + '|' + $bbm + '|' + $prod");
        builder.AppendLine("Oem-Log ('probe: ' + $probe)");
        builder.AppendLine("$rules = Get-Content -Path (Join-Path $oemDir 'rules.json') -Raw -Encoding UTF8 | ConvertFrom-Json");
        builder.AppendLine("$info = Get-Content -Path (Join-Path $oemDir 'info.json') -Raw -Encoding UTF8 | ConvertFrom-Json");
        builder.AppendLine("$brand = $null");
        builder.AppendLine("if ($null -ne $rules) {");
        builder.AppendLine("  foreach ($r in $rules) {");
        builder.AppendLine("    if ($null -ne $brand) { break }");
        builder.AppendLine("    for ($i = 1; $i -lt $r.Count; $i++) {");
        builder.AppendLine("      if ($probe.IndexOf([string]$r[$i], [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { $brand = [string]$r[0]; break }");
        builder.AppendLine("    }");
        builder.AppendLine("  }");
        builder.AppendLine("}");
        builder.AppendLine("if ($null -eq $brand) { Oem-Log 'no brand matched'; return }");
        builder.AppendLine("Set-Content -Path (Join-Path $oemDir 'brand.txt') -Value $brand -Encoding Ascii");
        builder.AppendLine("$k = 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\OEMInformation'");
        builder.AppendLine("New-Item -Path $k -Force | Out-Null");
        builder.AppendLine("$prop = $info.PSObject.Properties[$brand]");
        builder.AppendLine("if ($null -ne $prop) {");
        builder.AppendLine("  $row = $prop.Value");
        builder.AppendLine("  Set-ItemProperty -Path $k -Name 'Manufacturer' -Value ([string]$row[0]) -Type String");
        builder.AppendLine("  if ($prod.Length -gt 0) { Set-ItemProperty -Path $k -Name 'Model' -Value $prod -Type String }");
        builder.AppendLine("  if ($row[1]) { Set-ItemProperty -Path $k -Name 'SupportURL' -Value ([string]$row[1]) -Type String }");
        builder.AppendLine("  if ($row[2]) { Set-ItemProperty -Path $k -Name 'SupportHours' -Value ([string]$row[2]) -Type String }");
        builder.AppendLine("  if ($row[3]) { Set-ItemProperty -Path $k -Name 'SupportPhone' -Value ([string]$row[3]) -Type String }");
        builder.AppendLine("}");
        builder.AppendLine("Oem-Log ('applied brand=' + $brand)");
        return builder.ToString();
    }

    private static string RenderLogoChunkScript(string brandId, string chunk)
    {
        var builder = new StringBuilder(512 + chunk.Length);
        builder.AppendLine("# DesktopOps OEM logo chunk (" + brandId + ")");
        builder.AppendLine("$oemDir = " + OemDirLiteral);
        builder.AppendLine("$brandFile = Join-Path $oemDir 'brand.txt'");
        builder.AppendLine("if (Test-Path $brandFile) {");
        builder.AppendLine("  $b = ([string](Get-Content -Path $brandFile -Raw)).Trim()");
        builder.AppendLine("  if ($b -eq " + Ps(brandId) + ") { Add-Content -Path (Join-Path $oemDir " + Ps("logo-" + brandId + ".b64") + ") -Value " + Ps(chunk) + " -NoNewline -Encoding Ascii }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string RenderLogoFinalizeScript(string brandId)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# DesktopOps OEM logo finalize (" + brandId + ")");
        builder.AppendLine("$ErrorActionPreference = 'Continue'");
        builder.AppendLine("$oemDir = " + OemDirLiteral);
        builder.AppendLine("function Oem-Log([string]$m) { $t = [string]$m; $t = $t -replace '(?<=://)[^/\\s:@]+:[^/\\s@]+@', '<redacted>@'; $t = $t -replace '(?i)\\b(password|passwd|pwd|token|secret|api[_-]?key|authorization)(\\s*[=:]\\s*)(\"(?:\\\\.|[^\"\\\\])*\"|[^\\s;,}\\]]+)', '$1$2<redacted>'; $t = $t -replace '(?i)(?<!\\S)(--?(?:password|passwd|pwd|token|secret|api-key|apikey))\\s+(\"[^\"]*\"|[^\\s]+)', '$1 <redacted>'; try { [IO.File]::AppendAllText((Join-Path $oemDir 'oem.log'), ((Get-Date).ToString('s') + ' ' + $t) + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false))) } catch { [Console]::Error.WriteLine('log-write-failed: oem') } }");
        builder.AppendLine("$brandFile = Join-Path $oemDir 'brand.txt'");
        builder.AppendLine("if (Test-Path $brandFile) {");
        builder.AppendLine("  $b = ([string](Get-Content -Path $brandFile -Raw)).Trim()");
        builder.AppendLine("  if ($b -eq " + Ps(brandId) + ") {");
        builder.AppendLine("    $src = Join-Path $oemDir " + Ps("logo-" + brandId + ".b64"));
        builder.AppendLine("    if (Test-Path $src) {");
        builder.AppendLine("      try {");
        builder.AppendLine("        $bytes = [Convert]::FromBase64String((([string](Get-Content -Path $src -Raw)) -replace '\\s', ''))");
        builder.AppendLine("        $dst = Join-Path $env:SystemRoot 'System32\\OemLogo.bmp'");
        builder.AppendLine("        if (Test-Path $dst) { Copy-Item -Path $dst -Destination (Join-Path $env:SystemRoot 'System32\\Backupoemlogo.bmp') -Force }");
        builder.AppendLine("        [System.IO.File]::WriteAllBytes($dst, $bytes)");
        builder.AppendLine("        $k = 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\OEMInformation'");
        builder.AppendLine("        New-Item -Path $k -Force | Out-Null");
        builder.AppendLine("        Set-ItemProperty -Path $k -Name 'Logo' -Value $dst -Type String");
        builder.AppendLine("        Oem-Log ('logo applied: ' + $dst)");
        builder.AppendLine("      } catch { Oem-Log ('logo failed: ' + $_.Exception.Message) }");
        builder.AppendLine("      Remove-Item -Path $src -Force -ErrorAction SilentlyContinue");
        builder.AppendLine("    }");
        builder.AppendLine("  }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string BuildRulesJson(List<OemBrand> brands)
    {
        var builder = new StringBuilder();
        builder.Append('[');
        for (var i = 0; i < brands.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append('[').Append(JsonString(brands[i].Id!));
            foreach (var keyword in brands[i].Match)
            {
                builder.Append(',').Append(JsonString(keyword));
            }

            builder.Append(']');
        }

        builder.Append(']');
        return builder.ToString();
    }

    private static string BuildInfoJson(List<OemBrand> brands)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        for (var i = 0; i < brands.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            var brand = brands[i];
            builder.Append(JsonString(brand.Id!)).Append(":[")
                .Append(JsonString(brand.Manufacturer!)).Append(',')
                .Append(JsonString(brand.SupportUrl ?? string.Empty)).Append(',')
                .Append(JsonString(brand.SupportHours ?? string.Empty)).Append(',')
                .Append(JsonString(brand.SupportPhone ?? string.Empty))
                .Append(']');
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static string JsonString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (ch < 0x20)
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static string Ps(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
