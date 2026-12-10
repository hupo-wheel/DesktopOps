using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

/// <summary>条件树静态评估：按待安装镜像 OS 判定适用性。</summary>
public sealed class OptimizeConditionEvaluatorTests
{
    private static readonly ImageOsInfo Win81 = new(6, 3, 9600);
    private static readonly ImageOsInfo Win10 = new(10, 0, 19045);

    [Theory]
    [InlineData(6, 3, 9600, OptimizeApplicability.Applies)]
    [InlineData(10, 0, 19045, OptimizeApplicability.DoesNotApply)]
    public void Os_Equality_MatchesByPrefix(
        int major, int minor, int build, OptimizeApplicability expected)
    {
        var condition = new OptimizeCondition { Kind = "os", Op = "", Version = "6.3" };

        OptimizeConditionEvaluator.Evaluate(condition, new ImageOsInfo(major, minor, build))
            .Should().Be(expected);
    }

    [Fact]
    public void Os_UnknownImage_ReturnsUnknown()
        => OptimizeConditionEvaluator
            .Evaluate(new OptimizeCondition { Kind = "os", Op = ">=", Version = "6.4" }, null)
            .Should().Be(OptimizeApplicability.Unknown);

    [Theory]
    [InlineData(">=", "6.4", OptimizeApplicability.Applies)]
    [InlineData("<", "6.4", OptimizeApplicability.DoesNotApply)]
    [InlineData("<>", "10.0", OptimizeApplicability.DoesNotApply)]
    [InlineData("<=", "10.0", OptimizeApplicability.Applies)]
    [InlineData(">", "10.0.19045", OptimizeApplicability.DoesNotApply)]
    public void Os_Operators_CompareByVersionParts(
        string op, string version, OptimizeApplicability expected)
        => OptimizeConditionEvaluator
            .Evaluate(new OptimizeCondition { Kind = "os", Op = op, Version = version }, Win10)
            .Should().Be(expected);

    [Fact]
    public void And_FalseOs_OverridesUnknownRuntimeCondition()
    {
        var condition = new OptimizeCondition
        {
            Kind = "and",
            Children =
            [
                new OptimizeCondition { Kind = "os", Op = "", Version = "10.0" },
                new OptimizeCondition { Kind = "reg", Hive = "HKLM", Key = "X" }
            ]
        };

        OptimizeConditionEvaluator.Evaluate(condition, Win81)
            .Should().Be(OptimizeApplicability.DoesNotApply);
        OptimizeConditionEvaluator.Evaluate(condition, Win10)
            .Should().Be(OptimizeApplicability.Unknown);
    }

    [Fact]
    public void Or_TrueOs_OverridesUnknownRuntimeCondition()
    {
        var condition = new OptimizeCondition
        {
            Kind = "or",
            Children =
            [
                new OptimizeCondition { Kind = "os", Op = ">=", Version = "6.4" },
                new OptimizeCondition { Kind = "reg", Hive = "HKLM", Key = "X" }
            ]
        };

        OptimizeConditionEvaluator.Evaluate(condition, Win10)
            .Should().Be(OptimizeApplicability.Applies);
        OptimizeConditionEvaluator.Evaluate(condition, Win81)
            .Should().Be(OptimizeApplicability.Unknown);
    }

    [Fact]
    public void Not_InvertsVerdict()
    {
        var condition = new OptimizeCondition
        {
            Kind = "not",
            Children = [new OptimizeCondition { Kind = "os", Op = "", Version = "6.3" }]
        };

        OptimizeConditionEvaluator.Evaluate(condition, Win81)
            .Should().Be(OptimizeApplicability.DoesNotApply);
        OptimizeConditionEvaluator.Evaluate(condition, Win10)
            .Should().Be(OptimizeApplicability.Applies);
    }

    [Fact]
    public void Never_And_NullCondition_AreDecided()
    {
        OptimizeConditionEvaluator.Evaluate(new OptimizeCondition { Kind = "never" }, Win10)
            .Should().Be(OptimizeApplicability.DoesNotApply);
        OptimizeConditionEvaluator.Evaluate(null, Win10)
            .Should().Be(OptimizeApplicability.Applies);
    }

    [Fact]
    public void RuntimeKinds_And_Arch_AreUnknown()
    {
        foreach (var kind in new[] { "arch", "reg", "file", "service" })
        {
            OptimizeConditionEvaluator.Evaluate(new OptimizeCondition { Kind = kind }, Win10)
                .Should().Be(OptimizeApplicability.Unknown);
        }
    }

    [Fact]
    public void RealCatalog_OsVariants_AreMutuallyExclusive()
    {
        var catalog = OptimizeCatalogLoader.Load(FindCatalog());
        var items = catalog.AllItems().ToDictionary(item => item.Id!, StringComparer.Ordinal);

        // g05-i09 仅 Windows 8.1；g05-i10 仅 Windows 10：同一显示名的两条件变体互斥。
        OptimizeConditionEvaluator.Evaluate(items["g05-i09"].Condition, Win81)
            .Should().NotBe(OptimizeApplicability.DoesNotApply);
        OptimizeConditionEvaluator.Evaluate(items["g05-i10"].Condition, Win81)
            .Should().Be(OptimizeApplicability.DoesNotApply);
        OptimizeConditionEvaluator.Evaluate(items["g05-i09"].Condition, Win10)
            .Should().Be(OptimizeApplicability.DoesNotApply);
        OptimizeConditionEvaluator.Evaluate(items["g05-i10"].Condition, Win10)
            .Should().NotBe(OptimizeApplicability.DoesNotApply);

        // g14-i05 仅 <6.4；g14-i06 显式 >=6.4。
        OptimizeConditionEvaluator.Evaluate(items["g14-i05"].Condition, Win10)
            .Should().Be(OptimizeApplicability.DoesNotApply);
        OptimizeConditionEvaluator.Evaluate(items["g14-i06"].Condition, Win10)
            .Should().Be(OptimizeApplicability.Applies);

        var hidden = catalog.AllItems().Count(item =>
            OptimizeConditionEvaluator.Evaluate(item.Condition, Win10)
                == OptimizeApplicability.DoesNotApply);
        hidden.Should().BeGreaterThanOrEqualTo(2);
    }

    private static string FindCatalog()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "optimize", "dismpp-catalog.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/optimize/dismpp-catalog.yaml。");
    }
}
