using System.Globalization;
using System.Xml.Linq;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>Dism++ Data.xml 的 SystemOptimization 数据导入结果。</summary>
/// <param name="Catalog">转换后的优化清单。</param>
/// <param name="SkippedOperations">无法转换而被跳过的操作说明（例如 FileCreateByZIP 资源释放）。</param>
public sealed record DismppImportResult(OptimizeCatalog Catalog, IReadOnlyList<string> SkippedOperations);

/// <summary>
/// 将 Dism++（MIT License，Copyright (c) 2016 Chuyu-Team）Data.xml 中的 SystemOptimization
/// 转换为 DesktopOps 自有优化清单模型：条目级 Applicable 作为运行期守卫，
/// Current/System 的 True 与 Dropdown 作为执行操作，State/False/Default 一律不导入。
/// </summary>
public static class DismppCatalogImporter
{
    /// <summary>从 Data.xml 文件导入。</summary>
    /// <param name="path">Data.xml 路径。</param>
    /// <returns>导入结果。</returns>
    public static DismppImportResult ImportFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Import(File.ReadAllText(path), path);
    }

    /// <summary>从 Data.xml 文本导入。</summary>
    /// <param name="xmlText">XML 全文。</param>
    /// <param name="sourceLabel">用于报错的来源标识。</param>
    /// <returns>导入结果。</returns>
    public static DismppImportResult Import(string xmlText, string sourceLabel)
    {
        ArgumentNullException.ThrowIfNull(xmlText);
        XDocument document;
        try
        {
            document = XDocument.Parse(xmlText);
        }
        catch (System.Xml.XmlException exception)
        {
            throw new OptimizeCatalogException(sourceLabel, "XML 解析失败：" + exception.Message);
        }

        var root = document.Descendants("SystemOptimization").FirstOrDefault()
            ?? throw new OptimizeCatalogException(sourceLabel, "缺少 SystemOptimization 节点。");

        var catalog = new OptimizeCatalog
        {
            SchemaVersion = 1,
            Kind = OptimizeCatalogLoader.ExpectedKind,
            Metadata = new OptimizeCatalogMetadata
            {
                Id = "dismpp-system-optimization",
                DisplayName = "Dism++ 系统优化",
                Description = "由 Dism++ 10.1.1002.1B SystemOptimization 数据转换生成的系统优化清单（当前用户与系统级注册表调整、服务启动类型与部分系统开关）。",
                Attribution = "Copyright (c) 2016 Chuyu-Team, MIT License (Dism++ 10.1.1002.1B SystemOptimization data)."
            }
        };
        var skipped = new List<string>();
        var groupIndex = 0;
        foreach (var groupElement in root.Elements("Group"))
        {
            groupIndex++;
            var group = new OptimizeGroup
            {
                Id = string.Create(CultureInfo.InvariantCulture, $"g{groupIndex:D2}"),
                Name = CleanName(RequiredAttribute(groupElement, "Name", sourceLabel))
            };
            var itemIndex = 0;
            foreach (var itemElement in groupElement.Elements("Item"))
            {
                itemIndex++;
                var item = ConvertItem(
                    itemElement,
                    string.Create(CultureInfo.InvariantCulture, $"{group.Id}-i{itemIndex:D2}"),
                    sourceLabel,
                    skipped);
                if (item is not null)
                {
                    group.Items.Add(item);
                }
            }

            if (group.Items.Count > 0)
            {
                catalog.Groups.Add(group);
            }
        }

        if (catalog.Groups.Count == 0)
        {
            throw new OptimizeCatalogException(sourceLabel, "SystemOptimization 中没有可导入的分组。");
        }

        return new DismppImportResult(catalog, skipped);
    }

    private static OptimizeItem? ConvertItem(
        XElement element,
        string id,
        string source,
        List<string> skipped)
    {
        var type = RequiredAttribute(element, "Type", source);
        var name = CleanName(RequiredAttribute(element, "Name", source));
        var item = new OptimizeItem
        {
            Id = id,
            Name = name,
            Kind = type switch
            {
                "CheckBox" => "checkbox",
                "Combo" => "combo",
                _ => throw new OptimizeCatalogException(source, $"条目 {id} 的 Type 不受支持：{type}")
            },
            Condition = ParseApplicable(element.Element("Applicable"), source, id)
        };

        var included = item.Kind == "checkbox"
            ? ConvertCheckBox(element, item, source, skipped)
            : ConvertCombo(element, item, source, skipped);
        return included ? item : null;
    }

    private static bool ConvertCheckBox(
        XElement element,
        OptimizeItem item,
        string source,
        List<string> skipped)
    {
        var dynamicDropped = false;
        foreach (var sectionName in new[] { "System", "Current" })
        {
            var activate = element.Element(sectionName)?.Element("True")?.Element("Activate");
            if (activate is null)
            {
                continue;
            }

            ImportActivate(activate, item.Operations, item, source, skipped, ref dynamicDropped);
            CaptureWarning(element.Element(sectionName)!.Element("True")!, item);
        }

        if (item.Operations.Count == 0)
        {
            if (dynamicDropped)
            {
                skipped.Add($"{item.Id} {item.Name}: 仅含 Dism++ 交互式操作，条目整体跳过");
                return false;
            }

            throw new OptimizeCatalogException(source, $"条目 {item.Id} 没有可导入的 True 操作。");
        }

        return true;
    }

    private static bool ConvertCombo(
        XElement element,
        OptimizeItem item,
        string source,
        List<string> skipped)
    {
        if (element.Element("System")?.Element("True") is not null
            || element.Element("Current")?.Element("True") is not null)
        {
            throw new OptimizeCatalogException(source, $"combo 条目 {item.Id} 出现未预期的 True 段。");
        }

        var options = new List<OptimizeOption>();
        var byName = new Dictionary<string, OptimizeOption>(StringComparer.Ordinal);
        foreach (var sectionName in new[] { "Current", "System" })
        {
            var dropdowns = element.Element(sectionName)?.Elements("Dropdown");
            if (dropdowns is null)
            {
                continue;
            }

            foreach (var dropdown in dropdowns)
            {
                var optionName = CleanName(RequiredAttribute(dropdown, "Name", source));
                if (!byName.TryGetValue(optionName, out var option))
                {
                    option = new OptimizeOption
                    {
                        Id = string.Create(CultureInfo.InvariantCulture, $"{item.Id}-o{options.Count + 1:D2}"),
                        Name = optionName
                    };
                    byName.Add(optionName, option);
                    options.Add(option);
                }

                var activate = dropdown.Element("Activate");
                if (activate is not null)
                {
                    var dynamicDropped = false;
                    ImportActivate(activate, option.Operations, option, source, skipped, ref dynamicDropped);
                    if (dynamicDropped && option.Operations.Count == 0)
                    {
                        skipped.Add($"{option.Id} {option.Name}: 仅含 Dism++ 交互式操作，选项跳过");
                        options.Remove(option);
                        byName.Remove(optionName);
                    }
                }
            }
        }

        foreach (var option in options)
        {
            if (option.Operations.Count == 0)
            {
                throw new OptimizeCatalogException(source, $"选项 {option.Id} 没有可导入的操作。");
            }
        }

        item.Options.AddRange(options);
        if (options.Count == 0)
        {
            skipped.Add($"{item.Id} {item.Name}: 组合框没有任何可导入的选项，条目跳过");
            return false;
        }

        return true;
    }

    private static void ImportActivate(
        XElement activate,
        List<OptimizeOperation> operations,
        object owner,
        string source,
        List<string> skipped,
        ref bool dynamicDropped)
    {
        foreach (var child in activate.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "RegWrite" when IsInteractive(child):
                    dynamicDropped = true;
                    skipped.Add(
                        OwnerId(owner)
                        + ": 跳过交互式注册表写入（"
                        + (child.Attribute("Value")?.Value ?? "?")
                        + " = "
                        + (child.Attribute("Data")?.Value ?? "?")
                        + "）");
                    break;
                case "RegWrite":
                    AddOperationDedup(operations, ParseRegWrite(child, source));
                    break;
                case "RegDelete":
                    AddOperationDedup(operations, ParseRegDelete(child, source));
                    break;
                case "RegMove":
                    AddOperationDedup(operations, ParseRegMove(child, source));
                    break;
                case "SetServiceStart":
                    AddOperationDedup(operations, ParseServiceStart(child, source));
                    break;
                case "ExplorerNotify":
                    ApplyExplorerNotify(child, owner, source);
                    break;
                case "FileCreateByZIP":
                {
                    var path = child.Attribute("Path")?.Value ?? "?";
                    if (BlankIconAsset.IsTargetPath(path) || BlankIconAsset.IsLegacyTargetPath(path))
                    {
                        var asset = new OptimizeOperation
                        {
                            Kind = "assetWrite",
                            Asset = BlankIconAsset.AssetName,
                            Path = BlankIconAsset.TargetPath
                        };
                        if (!operations.Any(existing => SameOperation(existing, asset)))
                        {
                            // 资产写入必须排在引用它的 Shell Icons 注册表写入之前。
                            operations.Insert(0, asset);
                        }

                        break;
                    }

                    skipped.Add(OwnerId(owner) + ": FileCreateByZIP " + path);
                    if (owner is OptimizeItem skipItem)
                    {
                        SetOwnerNote(skipItem);
                    }

                    break;
                }
                default:
                    throw new OptimizeCatalogException(
                        source,
                        $"未支持的操作元素：{child.Name.LocalName}");
            }
        }

        var restart = activate.Attribute("Restart")?.Value;
        if (restart is not null)
        {
            if (!string.Equals(restart, "Explorer", StringComparison.Ordinal))
            {
                throw new OptimizeCatalogException(source, $"未支持的 Restart 值：{restart}");
            }

            SetOwnerNotify(owner);
        }
    }

    private static bool IsInteractive(XElement regWrite)
        => string.Equals(regWrite.Attribute("Fun")?.Value, "True", StringComparison.Ordinal)
            || (regWrite.Attribute("Data")?.Value.StartsWith('?') ?? false);

    private static string OwnerId(object owner)
        => owner is OptimizeItem item ? item.Id! : ((OptimizeOption)owner).Id!;

    private static void SetOwnerNote(OptimizeItem item)
    {
        const string note = "跳过 1 个 Dism++ 专有文件释放操作（需要 Dism++ 资源包，未导入）。";
        item.Note = item.Note is null ? note : item.Note + " " + note;
    }

    private static void ApplyExplorerNotify(XElement element, object owner, string source)
    {
        var type = element.Attribute("Type")?.Value ?? "Custom";
        switch (type)
        {
            case "Custom":
            case "AssocChanged":
                SetOwnerNotify(owner);
                break;
            case "Cmd":
                var command = NormalizeCommand(element.Attribute("Cmd")?.Value, source);
                if (string.Equals(command, "NETSH WFP SET OPTIONS NETEVENTS=OFF", StringComparison.OrdinalIgnoreCase))
                {
                    AddOwnerOperation(owner, new OptimizeOperation { Kind = "wfpNetworkEvents", Enabled = false });
                }
                else if (string.Equals(command, "NETSH WFP SET OPTIONS NETEVENTS=ON", StringComparison.OrdinalIgnoreCase))
                {
                    AddOwnerOperation(owner, new OptimizeOperation { Kind = "wfpNetworkEvents", Enabled = true });
                }
                else if (string.Equals(command, "POWERCFG -HIBERNATE OFF", StringComparison.OrdinalIgnoreCase))
                {
                    AddOwnerOperation(owner, new OptimizeOperation { Kind = "hibernate", Enabled = false });
                }
                else if (string.Equals(command, "POWERCFG -HIBERNATE ON", StringComparison.OrdinalIgnoreCase))
                {
                    AddOwnerOperation(owner, new OptimizeOperation { Kind = "hibernate", Enabled = true });
                }
                else
                {
                    throw new OptimizeCatalogException(source, $"未支持的 ExplorerNotify 命令：{command}");
                }

                break;
            default:
                throw new OptimizeCatalogException(source, $"未支持的 ExplorerNotify 类型：{type}");
        }
    }

    private static string NormalizeCommand(string? command, string source)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new OptimizeCatalogException(source, "ExplorerNotify 命令为空。");
        }

        return string.Join(' ', command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static void SetOwnerNotify(object owner)
    {
        switch (owner)
        {
            case OptimizeItem item:
                item.NotifyExplorer = true;
                break;
            case OptimizeOption option:
                option.NotifyExplorer = true;
                break;
        }
    }

    private static void AddOwnerOperation(object owner, OptimizeOperation operation)
    {
        switch (owner)
        {
            case OptimizeItem item:
                AddOperationDedup(item.Operations, operation);
                break;
            case OptimizeOption option:
                AddOperationDedup(option.Operations, operation);
                break;
        }
    }

    private static void AddOperationDedup(List<OptimizeOperation> operations, OptimizeOperation operation)
    {
        // Dism++ 的 System/Current 段常包含完全相同的操作（如 HKCR 双写），按结构去重。
        if (!operations.Any(existing => SameOperation(existing, operation)))
        {
            operations.Add(operation);
        }
    }

    private static bool SameOperation(OptimizeOperation a, OptimizeOperation b)
        => string.Equals(a.Kind, b.Kind, StringComparison.Ordinal)
            && string.Equals(a.Hive, b.Hive, StringComparison.Ordinal)
            && string.Equals(a.Key, b.Key, StringComparison.Ordinal)
            && string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && string.Equals(a.Type, b.Type, StringComparison.Ordinal)
            && string.Equals(a.Data, b.Data, StringComparison.Ordinal)
            && string.Equals(a.Operator, b.Operator, StringComparison.Ordinal)
            && a.X86View == b.X86View
            && string.Equals(a.NewHive, b.NewHive, StringComparison.Ordinal)
            && string.Equals(a.NewKey, b.NewKey, StringComparison.Ordinal)
            && string.Equals(a.NewName, b.NewName, StringComparison.Ordinal)
            && string.Equals(a.Service, b.Service, StringComparison.Ordinal)
            && a.StartType == b.StartType
            && a.Enabled == b.Enabled
            && string.Equals(a.Asset, b.Asset, StringComparison.Ordinal)
            && string.Equals(a.Path, b.Path, StringComparison.Ordinal);

    private static OptimizeOperation ParseRegWrite(XElement element, string source)
    {
        var (hive, key) = ParseRegPath(RequiredAttribute(element, "Key", source), source);
        var name = element.Attribute("Value")?.Value
            ?? throw new OptimizeCatalogException(source, "RegWrite 缺少 Value 属性。");
        var type = element.Attribute("Type")?.Value
            ?? throw new OptimizeCatalogException(source, "RegWrite 缺少 Type 属性。");
        var data = element.Attribute("Data")?.Value
            ?? throw new OptimizeCatalogException(source, "RegWrite 缺少 Data 属性。");
        var op = element.Attribute("Operator")?.Value;
        if (string.IsNullOrEmpty(op))
        {
            op = null;
        }
        else if (op is not ("|" or "&"))
        {
            throw new OptimizeCatalogException(source, $"未支持的 RegWrite Operator：{op}");
        }

        var normalizedData = BlankIconAsset.IsTargetPath(data) || BlankIconAsset.IsLegacyTargetPath(data)
            ? BlankIconAsset.TargetPath
            : data;
        return new OptimizeOperation
        {
            Kind = "regWrite",
            Hive = hive,
            Key = key,
            Name = name,
            Type = type,
            Data = normalizedData,
            Operator = op,
            X86View = ParseWow64(element, source)
        };
    }

    private static OptimizeOperation ParseRegDelete(XElement element, string source)
    {
        var (hive, key) = ParseRegPath(RequiredAttribute(element, "Key", source), source);
        return new OptimizeOperation
        {
            Kind = "regDelete",
            Hive = hive,
            Key = key,
            Name = element.Attribute("Value")?.Value,
            X86View = ParseWow64(element, source)
        };
    }

    private static OptimizeOperation ParseRegMove(XElement element, string source)
    {
        var (hive, key) = ParseRegPath(RequiredAttribute(element, "Key", source), source);
        var (newHive, newKey) = ParseRegPath(RequiredAttribute(element, "NewKey", source), source);
        var name = element.Attribute("Value")?.Value;
        var newName = element.Attribute("NewValue")?.Value;
        return new OptimizeOperation
        {
            Kind = "regMove",
            Hive = hive,
            Key = key,
            Name = name,
            NewHive = newHive,
            NewKey = newKey,
            NewName = newName,
            X86View = ParseWow64(element, source)
        };
    }

    private static OptimizeOperation ParseServiceStart(XElement element, string source)
    {
        var name = RequiredAttribute(element, "Name", source);
        var typeText = RequiredAttribute(element, "Type", source);
        if (!int.TryParse(typeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var startType)
            || startType is < 1 or > 4)
        {
            throw new OptimizeCatalogException(source, $"SetServiceStart 的 Type 非法：{typeText}");
        }

        return new OptimizeOperation
        {
            Kind = "serviceStart",
            Service = name,
            StartType = startType
        };
    }

    private static void CaptureWarning(XElement trueElement, OptimizeItem item)
    {
        if (item.Warning is not null)
        {
            return;
        }

        var warning = trueElement.Element("Warning")?.Value;
        if (!string.IsNullOrWhiteSpace(warning))
        {
            item.Warning = CleanName(warning);
        }
    }

    private static OptimizeCondition? ParseApplicable(XElement? applicable, string source, string owner)
    {
        if (applicable is null)
        {
            return null;
        }

        var children = applicable.Elements().Select(child => ParseCondition(child, source, owner)).ToList();
        return children.Count switch
        {
            0 => null,
            1 => children[0],
            _ => new OptimizeCondition { Kind = "and", Children = children }
        };
    }

    private static OptimizeCondition ParseCondition(XElement element, string source, string owner)
    {
        switch (element.Name.LocalName)
        {
            case "OSVersion":
                return new OptimizeCondition
                {
                    Kind = "os",
                    Op = element.Attribute("Compare")?.Value ?? string.Empty,
                    Version = element.Value.Trim()
                };
            case "RegExist":
            {
                var (hive, key) = ParseRegPath(RequiredAttribute(element, "Key", source), source);
                var compare = element.Attribute("Compare")?.Value;
                if (string.IsNullOrEmpty(compare))
                {
                    compare = null;
                }
                else if (compare is not ("&" or "N=="))
                {
                    throw new OptimizeCatalogException(source, $"未支持的 RegExist Compare：{compare}");
                }

                return new OptimizeCondition
                {
                    Kind = "reg",
                    Hive = hive,
                    Key = key,
                    Name = element.Attribute("Value")?.Value,
                    Type = element.Attribute("Type")?.Value,
                    Data = element.Attribute("Data")?.Value,
                    Compare = compare,
                    X86View = ParseWow64(element, source)
                };
            }
            case "FileExist":
            {
                var path = RequiredAttribute(element, "FilePath", source);
                if (path.Contains('?', StringComparison.Ordinal))
                {
                    throw new OptimizeCatalogException(source, $"未支持的动态文件路径：{path}（{owner}）");
                }

                return new OptimizeCondition { Kind = "file", Path = path };
            }
            case "QueryServiceStart":
            {
                var name = RequiredAttribute(element, "Name", source);
                int? startType = null;
                if (element.Attribute("Type")?.Value is { } typeText)
                {
                    startType = int.TryParse(typeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        ? parsed
                        : throw new OptimizeCatalogException(source, $"QueryServiceStart 的 Type 非法：{typeText}");
                }

                return new OptimizeCondition { Kind = "service", Service = name, StartType = startType };
            }
            case "Arch":
            {
                var arch = element.Value.Trim() switch
                {
                    "9" => "x64",
                    "0" => "x86",
                    var other => throw new OptimizeCatalogException(source, $"未支持的 Arch 值：{other}")
                };
                return new OptimizeCondition { Kind = "arch", Arch = arch };
            }
            case "ImageFlags":
                // Dism++ 扫描期环境位（VHD 启动 / PE）；首登运行时不处于这些环境，恒为假。
                return new OptimizeCondition { Kind = "never" };
            case "Not":
            {
                // 容器内多个子元素的隐含语义与 Applicable 一致：先与、再取反。
                var children = element.Elements()
                    .Select(child => ParseCondition(child, source, owner))
                    .ToList();
                if (children.Count == 0)
                {
                    throw new OptimizeCatalogException(source, $"Not 至少需要一个子元素（{owner}）。");
                }

                var inner = children.Count == 1
                    ? children[0]
                    : new OptimizeCondition { Kind = "and", Children = children };
                return new OptimizeCondition { Kind = "not", Children = [inner] };
            }
            case "And":
            case "Or":
            {
                var children = element.Elements()
                    .Select(child => ParseCondition(child, source, owner))
                    .ToList();
                return new OptimizeCondition
                {
                    Kind = element.Name.LocalName.ToLowerInvariant(),
                    Children = children
                };
            }
            default:
                throw new OptimizeCatalogException(
                    source,
                    $"未支持的条件元素：{element.Name.LocalName}（{owner}）");
        }
    }

    private static (string Hive, string Key) ParseRegPath(string path, string source)
    {
        var separator = path.IndexOf('\\', StringComparison.Ordinal);
        if (separator <= 0 || separator == path.Length - 1)
        {
            throw new OptimizeCatalogException(source, $"注册表路径非法：{path}");
        }

        var hive = path[..separator] switch
        {
            "HKEY_LOCAL_MACHINE" => "HKLM",
            "HKEY_CURRENT_USER" => "HKCU",
            "HKEY_USERS" => "HKU",
            "HKEY_CLASSES_ROOT" => "HKCR",
            "HKLM" or "HKCU" or "HKU" or "HKCR" => path[..separator],
            var other => throw new OptimizeCatalogException(source, $"未知注册表根：{other}")
        };
        return (hive, path[(separator + 1)..]);
    }

    private static bool ParseWow64(XElement element, string source)
        => element.Attribute("Wow64")?.Value switch
        {
            null or "False" => false,
            "True" => true,
            var other => throw new OptimizeCatalogException(source, $"未知 Wow64 值：{other}")
        };

    private static string RequiredAttribute(XElement element, string name, string source)
        => element.Attribute(name)?.Value
            ?? throw new OptimizeCatalogException(
                source,
                $"{element.Name.LocalName} 缺少 {name} 属性");

    private static string CleanName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.StartsWith('#') ? trimmed[1..].Trim() : trimmed;
    }
}