using System.Xml.Linq;

namespace DesktopOps.Core.Unattend;

/// <summary>节点级差异类型。</summary>
public enum UnattendChangeKind
{
    /// <summary>新增节点。</summary>
    NodeAdded = 0,

    /// <summary>删除节点。</summary>
    NodeRemoved = 1,

    /// <summary>字段值变化。</summary>
    FieldChanged = 2
}

/// <summary>一条节点级差异。</summary>
/// <param name="Kind">差异类型。</param>
/// <param name="Path">规范化节点路径。</param>
/// <param name="OldValue">旧值（叶节点）。</param>
/// <param name="NewValue">新值（叶节点）。</param>
public sealed record UnattendChange(
    UnattendChangeKind Kind,
    string Path,
    string? OldValue,
    string? NewValue);

/// <summary>unattend 文档的节点级差异对比。</summary>
public static class UnattendDiff
{
    /// <summary>对比两份文档；基线为空时不报告差异。</summary>
    /// <param name="before">旧文档。</param>
    /// <param name="after">新文档。</param>
    /// <returns>差异列表。</returns>
    public static IReadOnlyList<UnattendChange> Compare(XDocument? before, XDocument after)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (before?.Root is null || after.Root is null)
        {
            return [];
        }

        var beforeList = Flatten(before);
        var afterList = Flatten(after);
        var beforeMap = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var (path, element) in beforeList)
        {
            beforeMap.TryAdd(path, element);
        }

        var afterMap = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var (path, element) in afterList)
        {
            afterMap.TryAdd(path, element);
        }

        var changes = new List<UnattendChange>();
        foreach (var (path, element) in afterList)
        {
            if (beforeMap.ContainsKey(path))
            {
                continue;
            }

            var parent = ParentPath(path);
            if (parent is not null && !beforeMap.ContainsKey(parent))
            {
                continue;
            }

            changes.Add(new UnattendChange(UnattendChangeKind.NodeAdded, path, null, LeafValue(element)));
        }

        foreach (var (path, element) in beforeList)
        {
            if (afterMap.ContainsKey(path))
            {
                continue;
            }

            var parent = ParentPath(path);
            if (parent is not null && !afterMap.ContainsKey(parent))
            {
                continue;
            }

            changes.Add(new UnattendChange(UnattendChangeKind.NodeRemoved, path, LeafValue(element), null));
        }

        foreach (var (path, element) in afterList)
        {
            if (!beforeMap.TryGetValue(path, out var oldElement))
            {
                continue;
            }

            var oldValue = LeafValue(oldElement);
            var newValue = LeafValue(element);
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                changes.Add(new UnattendChange(UnattendChangeKind.FieldChanged, path, oldValue, newValue));
            }
        }

        return changes;
    }

    private static List<(string Path, XElement Element)> Flatten(XDocument document)
    {
        var list = new List<(string, XElement)>();
        if (document.Root is not null)
        {
            Add(list, document.Root, "/" + document.Root.Name.LocalName);
        }

        return list;
    }

    private static void Add(List<(string Path, XElement Element)> list, XElement element, string path)
    {
        list.Add((path, element));
        foreach (var child in element.Elements())
        {
            Add(list, child, path + "/" + child.Name.LocalName + Selector(child));
        }
    }

    private static string Selector(XElement element)
    {
        var pass = element.Attribute("pass")?.Value;
        if (pass is not null)
        {
            return "[@pass='" + pass + "']";
        }

        var name = element.Attribute("name")?.Value;
        if (name is not null)
        {
            return "[@name='" + name + "']";
        }

        if (element.Parent is null)
        {
            return string.Empty;
        }

        var siblings = element.Parent.Elements(element.Name).ToList();
        return siblings.Count > 1
            ? "[" + (siblings.IndexOf(element) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "]"
            : string.Empty;
    }

    private static string? ParentPath(string path)
    {
        var index = path.LastIndexOf('/');
        return index <= 0 ? null : path[..index];
    }

    private static string? LeafValue(XElement element)
        => element.HasElements ? null : element.Value;
}
