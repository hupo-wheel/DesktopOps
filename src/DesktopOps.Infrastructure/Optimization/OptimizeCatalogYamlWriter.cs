using System.Globalization;
using System.Text;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>把优化清单模型序列化为固定格式的 YAML 文本（供导入器输出）。</summary>
public static class OptimizeCatalogYamlWriter
{
    /// <summary>写出 YAML 文本（全部字符串使用单引号块，行尾 CRLF）。</summary>
    /// <param name="catalog">已构建的清单模型。</param>
    /// <returns>YAML 全文。</returns>
    public static string Write(OptimizeCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var builder = new StringBuilder();
        builder.Append("# Dism++ SystemOptimization 数据转换产物。\r\n");
        builder.Append("# 数据来源：Dism++ 10.1.1002.1B（Copyright (c) 2016 Chuyu-Team，MIT License）。\r\n");
        builder.Append("# 本文件由 DesktopOps 导入器生成，请勿手工编辑；重新生成：DesktopOps.Cli optimize import-dismpp。\r\n");
        builder.Append("schemaVersion: 1\r\n");
        builder.Append("kind: ").Append(Quote(OptimizeCatalogLoader.ExpectedKind)).Append("\r\n");
        var metadata = catalog.Metadata!;
        builder.Append("metadata:\r\n");
        AppendScalar(builder, 1, "id", metadata.Id);
        AppendScalar(builder, 1, "displayName", metadata.DisplayName);
        AppendScalar(builder, 1, "description", metadata.Description);
        if (metadata.Attribution is not null)
        {
            AppendScalar(builder, 1, "attribution", metadata.Attribution);
        }

        builder.Append("groups:\r\n");
        foreach (var group in catalog.Groups)
        {
            builder.Append("  - id: ").Append(Quote(group.Id)).Append("\r\n");
            AppendScalar(builder, 2, "name", group.Name);
            builder.Append("    items:\r\n");
            foreach (var item in group.Items)
            {
                AppendItem(builder, item);
            }
        }

        return builder.ToString();
    }

    private static void AppendItem(StringBuilder builder, OptimizeItem item)
    {
        builder.Append("      - id: ").Append(Quote(item.Id)).Append("\r\n");
        AppendScalar(builder, 4, "name", item.Name);
        AppendScalar(builder, 4, "kind", item.Kind);
        if (item.Warning is not null)
        {
            AppendScalar(builder, 4, "warning", item.Warning);
        }

        if (item.Note is not null)
        {
            AppendScalar(builder, 4, "note", item.Note);
        }

        if (item.Condition is not null)
        {
            builder.Append("        condition:\r\n");
            AppendCondition(builder, item.Condition, 5);
        }

        if (item.NotifyExplorer)
        {
            builder.Append("        notifyExplorer: true\r\n");
        }

        if (item.Operations.Count > 0)
        {
            builder.Append("        operations:\r\n");
            foreach (var operation in item.Operations)
            {
                AppendOperation(builder, operation, 5);
            }
        }

        if (item.Options.Count > 0)
        {
            builder.Append("        options:\r\n");
            foreach (var option in item.Options)
            {
                builder.Append("          - id: ").Append(Quote(option.Id)).Append("\r\n");
                AppendScalar(builder, 6, "name", option.Name);
                if (option.NotifyExplorer)
                {
                    builder.Append("            notifyExplorer: true\r\n");
                }

                builder.Append("            operations:\r\n");
                foreach (var operation in option.Operations)
                {
                    AppendOperation(builder, operation, 6);
                }
            }
        }
    }

    private static void AppendOperation(StringBuilder builder, OptimizeOperation operation, int markerLevel)
    {
        var indent = new string(' ', markerLevel * 2);
        var fieldIndent = indent + "  ";
        builder.Append(indent).Append("- kind: ").Append(Quote(operation.Kind)).Append("\r\n");
        void Field(string name, string value)
            => builder.Append(fieldIndent).Append(name).Append(": ").Append(Quote(value)).Append("\r\n");
        if (operation.Hive is not null)
        {
            Field("hive", operation.Hive);
        }

        if (operation.Key is not null)
        {
            Field("key", operation.Key);
        }

        if (operation.Name is not null)
        {
            Field("name", operation.Name);
        }

        if (operation.Type is not null)
        {
            Field("type", operation.Type);
        }

        if (operation.Data is not null)
        {
            Field("data", operation.Data);
        }

        if (operation.Operator is not null)
        {
            Field("operator", operation.Operator);
        }

        if (operation.X86View)
        {
            builder.Append(fieldIndent).Append("x86View: true\r\n");
        }

        if (operation.NewHive is not null)
        {
            Field("newHive", operation.NewHive);
        }

        if (operation.NewKey is not null)
        {
            Field("newKey", operation.NewKey);
        }

        if (operation.NewName is not null)
        {
            Field("newName", operation.NewName);
        }

        if (operation.Service is not null)
        {
            Field("service", operation.Service);
        }

        if (operation.StartType.HasValue)
        {
            builder.Append(fieldIndent)
                .Append("startType: ")
                .Append(operation.StartType.Value.ToString(CultureInfo.InvariantCulture))
                .Append("\r\n");
        }

        if (operation.Enabled.HasValue)
        {
            builder.Append(fieldIndent)
                .Append("enabled: ")
                .Append(operation.Enabled.Value ? "true" : "false")
                .Append("\r\n");
        }

        if (operation.Asset is not null)
        {
            Field("asset", operation.Asset);
        }

        if (operation.Path is not null)
        {
            Field("path", operation.Path);
        }
    }

    private static void AppendCondition(StringBuilder builder, OptimizeCondition condition, int level)
    {
        var indent = new string(' ', level * 2);
        builder.Append(indent).Append("kind: ").Append(Quote(condition.Kind)).Append("\r\n");
        AppendScalarIfSet(builder, level, "op", condition.Op);
        AppendScalarIfSet(builder, level, "version", condition.Version);
        AppendScalarIfSet(builder, level, "arch", condition.Arch);
        AppendScalarIfSet(builder, level, "hive", condition.Hive);
        AppendScalarIfSet(builder, level, "key", condition.Key);
        AppendScalarIfSet(builder, level, "name", condition.Name);
        AppendScalarIfSet(builder, level, "type", condition.Type);
        AppendScalarIfSet(builder, level, "data", condition.Data);
        AppendScalarIfSet(builder, level, "compare", condition.Compare);
        if (condition.X86View)
        {
            builder.Append(indent).Append("x86View: true\r\n");
        }

        AppendScalarIfSet(builder, level, "path", condition.Path);
        AppendScalarIfSet(builder, level, "service", condition.Service);
        if (condition.StartType.HasValue)
        {
            builder.Append(indent)
                .Append("startType: ")
                .Append(condition.StartType.Value.ToString(CultureInfo.InvariantCulture))
                .Append("\r\n");
        }

        if (condition.Children.Count > 0)
        {
            builder.Append(indent).Append("children:\r\n");
            foreach (var child in condition.Children)
            {
                builder.Append(indent).Append("  - ");
                AppendConditionInline(builder, child, level + 2);
            }
        }
    }

    private static void AppendConditionInline(StringBuilder builder, OptimizeCondition condition, int contentLevel)
    {
        // 调用方已写入 "- " 标记；首字段紧随其后，其余字段缩进到 contentLevel。
        var indent = new string(' ', contentLevel * 2);
        builder.Append("kind: ").Append(Quote(condition.Kind)).Append("\r\n");
        AppendScalarIfSet(builder, contentLevel, "op", condition.Op);
        AppendScalarIfSet(builder, contentLevel, "version", condition.Version);
        AppendScalarIfSet(builder, contentLevel, "arch", condition.Arch);
        AppendScalarIfSet(builder, contentLevel, "hive", condition.Hive);
        AppendScalarIfSet(builder, contentLevel, "key", condition.Key);
        AppendScalarIfSet(builder, contentLevel, "name", condition.Name);
        AppendScalarIfSet(builder, contentLevel, "type", condition.Type);
        AppendScalarIfSet(builder, contentLevel, "data", condition.Data);
        AppendScalarIfSet(builder, contentLevel, "compare", condition.Compare);
        if (condition.X86View)
        {
            builder.Append(indent).Append("x86View: true\r\n");
        }

        AppendScalarIfSet(builder, contentLevel, "path", condition.Path);
        AppendScalarIfSet(builder, contentLevel, "service", condition.Service);
        if (condition.StartType.HasValue)
        {
            builder.Append(indent)
                .Append("startType: ")
                .Append(condition.StartType.Value.ToString(CultureInfo.InvariantCulture))
                .Append("\r\n");
        }

        if (condition.Children.Count > 0)
        {
            builder.Append(indent).Append("children:\r\n");
            foreach (var child in condition.Children)
            {
                builder.Append(indent).Append("  - ");
                AppendConditionInline(builder, child, contentLevel + 2);
            }
        }
    }

    private static void AppendScalar(StringBuilder builder, int level, string name, string? value)
        => AppendScalarIfSet(builder, level, name, value);

    private static void AppendScalarIfSet(StringBuilder builder, int level, string name, string? value)
    {
        if (value is null)
        {
            return;
        }

        builder.Append(new string(' ', level * 2))
            .Append(name)
            .Append(": ")
            .Append(Quote(value))
            .Append("\r\n");
    }

    private static string Quote(string? value)
        => value is null ? "null" : "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
