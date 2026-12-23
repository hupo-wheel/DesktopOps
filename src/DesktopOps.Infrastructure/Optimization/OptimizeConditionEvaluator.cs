using System.Globalization;
using DesktopOps.Infrastructure.Images;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>条件树在“待安装镜像”维度的静态三值结论。</summary>
public enum OptimizeApplicability
{
    /// <summary>确定适用。</summary>
    Applies,

    /// <summary>确定不适用；界面上可安全隐藏（运行期守卫仍保留）。</summary>
    DoesNotApply,

    /// <summary>取决于目标机运行期状态（注册表/文件/服务等），无法静态判定。</summary>
    Unknown
}

/// <summary>
/// 按待安装镜像的系统版本静态评估条件树，用于隐藏确定不适用的条目。
/// OS 比较语义与首登脚本的 Test-OptOs 保持一致（按版本段前缀比较，空比较符为相等）。
/// </summary>
public static class OptimizeConditionEvaluator
{
    /// <summary>
    /// 界面可见性判定：镜像版本已知时仅隐藏确定不适用项；版本未知时只显示确定适用项（fail-safe）。
    /// </summary>
    /// <param name="condition">条件树（可为 null）。</param>
    /// <param name="imageOs">待安装镜像的 Windows 版本。</param>
    /// <returns>是否在界面上显示该条目。</returns>
    public static bool IsVisible(OptimizeCondition? condition, ImageOsInfo? imageOs)
        => imageOs is null
            ? Evaluate(condition, null) == OptimizeApplicability.Applies
            : Evaluate(condition, imageOs) != OptimizeApplicability.DoesNotApply;

    /// <summary>评估条目条件；无条件视为适用。</summary>
    /// <param name="condition">条件树（可为 null）。</param>
    /// <param name="imageOs">待安装镜像的 Windows 版本；null 表示未识别，os 条件返回未知。</param>
    /// <returns>三值结论。</returns>
    public static OptimizeApplicability Evaluate(OptimizeCondition? condition, ImageOsInfo? imageOs)
    {
        if (condition is null)
        {
            return OptimizeApplicability.Applies;
        }

        return condition.Kind switch
        {
            "and" => EvaluateAnd(condition.Children, imageOs),
            "or" => EvaluateOr(condition.Children, imageOs),
            "not" => Invert(condition.Children.Count > 0
                ? Evaluate(condition.Children[0], imageOs)
                : OptimizeApplicability.Unknown),
            "os" => EvaluateOs(condition, imageOs),
            "arch" => OptimizeApplicability.Unknown,
            "never" => OptimizeApplicability.DoesNotApply,
            _ => OptimizeApplicability.Unknown
        };
    }

    private static OptimizeApplicability EvaluateAnd(
        List<OptimizeCondition> children,
        ImageOsInfo? imageOs)
    {
        var result = OptimizeApplicability.Applies;
        foreach (var child in children)
        {
            var current = Evaluate(child, imageOs);
            if (current == OptimizeApplicability.DoesNotApply)
            {
                return OptimizeApplicability.DoesNotApply;
            }

            if (current == OptimizeApplicability.Unknown)
            {
                result = OptimizeApplicability.Unknown;
            }
        }

        return result;
    }

    private static OptimizeApplicability EvaluateOr(
        List<OptimizeCondition> children,
        ImageOsInfo? imageOs)
    {
        var result = OptimizeApplicability.DoesNotApply;
        foreach (var child in children)
        {
            var current = Evaluate(child, imageOs);
            if (current == OptimizeApplicability.Applies)
            {
                return OptimizeApplicability.Applies;
            }

            if (current == OptimizeApplicability.Unknown)
            {
                result = OptimizeApplicability.Unknown;
            }
        }

        return result;
    }

    private static OptimizeApplicability Invert(OptimizeApplicability value) => value switch
    {
        OptimizeApplicability.Applies => OptimizeApplicability.DoesNotApply,
        OptimizeApplicability.DoesNotApply => OptimizeApplicability.Applies,
        _ => OptimizeApplicability.Unknown
    };

    private static OptimizeApplicability EvaluateOs(OptimizeCondition condition, ImageOsInfo? imageOs)
    {
        if (imageOs is null || string.IsNullOrWhiteSpace(condition.Version))
        {
            return OptimizeApplicability.Unknown;
        }

        var parts = condition.Version.Split('.');
        // 第 4 段是 revision，镜像版本信息中没有该字段，无法静态判定。
        if (parts.Length > 3)
        {
            return OptimizeApplicability.Unknown;
        }

        Span<int> actual = [imageOs.Major, imageOs.Minor, imageOs.Build];
        var compare = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var expected))
            {
                return OptimizeApplicability.Unknown;
            }

            if (actual[i] < expected)
            {
                compare = -1;
                break;
            }

            if (actual[i] > expected)
            {
                compare = 1;
                break;
            }
        }

        bool? applies = condition.Op switch
        {
            null or "" => compare == 0,
            "<" => compare < 0,
            "<=" => compare <= 0,
            ">" => compare > 0,
            ">=" => compare >= 0,
            "<>" => compare != 0,
            _ => null
        };
        return applies switch
        {
            true => OptimizeApplicability.Applies,
            false => OptimizeApplicability.DoesNotApply,
            _ => OptimizeApplicability.Unknown
        };
    }
}
