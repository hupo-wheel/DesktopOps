using DesktopOps.Core.Deployment;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Deployment;

public sealed class DeployRuleCatalogTests
{
    [Fact]
    public void Segments_Are_Contiguous_And_Independently_Numbered()
    {
        DeployRuleCatalog.All.Select(item => item.Id).Should().HaveCount(21);

        DeployRuleCatalog.All.Take(9).Should().OnlyContain(item => item.Segment == DeployRuleSegment.Common);
        DeployRuleCatalog.All.Skip(9).Take(6).Should().OnlyContain(item => item.Segment == DeployRuleSegment.PlanR);
        DeployRuleCatalog.All.Skip(15).Take(6).Should().OnlyContain(item => item.Segment == DeployRuleSegment.Preparation);

        AssertNumbering(DeployRuleCatalog.Common, "C");
        AssertNumbering(DeployRuleCatalog.PlanR, "R");
        AssertNumbering(DeployRuleCatalog.Preparation, "P");
    }

    [Fact]
    public void Rule_Ids_Are_Unique()
    {
        DeployRuleCatalog.All.Select(item => item.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Multiple_Esp_Candidates_Block_R01()
    {
        var evaluations = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            EspDecision = EspSelectionKind.NeedsUserSelection
        });

        EvaluationOf(evaluations, "R01").Outcome.Should().Be(DeployRuleOutcome.Blocked);
        DeployRuleEvaluator.IsBlocked(evaluations).Should().BeTrue();
    }

    [Fact]
    public void Zero_Esp_Candidates_Block_R01()
    {
        var evaluations = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            EspDecision = EspSelectionKind.NoCandidate
        });

        EvaluationOf(evaluations, "R01").Outcome.Should().Be(DeployRuleOutcome.Blocked);
        EvaluationOf(evaluations, "R01").Message.Should().Contain("未发现合法 ESP");
    }

    [Fact]
    public void Unique_Esp_Passes_R01()
    {
        var evaluations = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            EspDecision = EspSelectionKind.AutoSelected
        });

        EvaluationOf(evaluations, "R01").Outcome.Should().Be(DeployRuleOutcome.Pass);
    }

    [Fact]
    public void Running_System_Disk_Is_Only_Warning_In_Plan_Mode()
    {
        var plan = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            TargetIsRunningSystem = true,
            PlanMode = true
        });
        EvaluationOf(plan, "C04").Outcome.Should().Be(DeployRuleOutcome.Warning);
        DeployRuleEvaluator.IsBlocked(plan).Should().BeFalse();

        var execution = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            TargetIsRunningSystem = true,
            PlanMode = false
        });
        EvaluationOf(execution, "C04").Outcome.Should().Be(DeployRuleOutcome.Blocked);
    }

    [Fact]
    public void Esd_Feature_Skip_Is_Warning_And_Apply_Format_Passes()
    {
        var evaluations = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            Format = ImageFileFormat.Esd,
            FeaturesRequireOfflineSkip = true
        });

        EvaluationOf(evaluations, "C06").Outcome.Should().Be(DeployRuleOutcome.Pass);
        EvaluationOf(evaluations, "P05").Outcome.Should().Be(DeployRuleOutcome.Warning);
        DeployRuleEvaluator.IsBlocked(evaluations).Should().BeFalse();
    }

    [Fact]
    public void Cache_Miss_Is_Not_Evaluated_And_Invalid_Is_Blocked()
    {
        var miss = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            CacheState = ImageCacheState.Miss
        });
        EvaluationOf(miss, "C08").Outcome.Should().Be(DeployRuleOutcome.NotEvaluated);

        var invalid = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            CacheState = ImageCacheState.Invalid
        });
        EvaluationOf(invalid, "C08").Outcome.Should().Be(DeployRuleOutcome.Blocked);
        DeployRuleEvaluator.IsBlocked(invalid).Should().BeTrue();
    }

    [Fact]
    public void Cache_Space_Blocked_Blocks_P03_With_Required_Size()
    {
        var evaluations = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            CacheState = ImageCacheState.SpaceBlocked,
            CacheRequiredBytes = 10L * 1024 * 1024 * 1024
        });

        var rule = EvaluationOf(evaluations, "P03");
        rule.Outcome.Should().Be(DeployRuleOutcome.Blocked);
        rule.Message.Should().Contain("空间不足");
    }

    [Fact]
    public void Non_Elevated_Is_Hard_Blocked_By_C09()
    {
        var blocked = DeployRuleEvaluator.Evaluate(new DeployRuleInputs
        {
            IsElevated = false
        });

        var rule = EvaluationOf(blocked, "C09");
        rule.Outcome.Should().Be(DeployRuleOutcome.Blocked);
        rule.Message.Should().Contain("退出码 2");
        rule.Message.Should().Contain("XML 回退");
        DeployRuleEvaluator.IsBlocked(blocked).Should().BeTrue();

        var pass = DeployRuleEvaluator.Evaluate(new DeployRuleInputs());
        EvaluationOf(pass, "C09").Outcome.Should().Be(DeployRuleOutcome.Pass);
    }

    [Fact]
    public void Evaluator_Covers_All_Rules_In_Catalog_Order()
    {
        var evaluations = DeployRuleEvaluator.Evaluate(new DeployRuleInputs());

        evaluations.Select(item => item.Rule.Id)
            .Should().Equal(DeployRuleCatalog.All.Select(item => item.Id));
    }

    private static DeployRuleEvaluation EvaluationOf(
        IReadOnlyList<DeployRuleEvaluation> evaluations,
        string id)
        => evaluations.Single(item => item.Rule.Id == id);

    private static void AssertNumbering(IReadOnlyList<DeployRule> rules, string prefix)
    {
        var numbers = rules
            .Select(rule =>
            {
                rule.Id.Should().StartWith(prefix);
                return int.Parse(rule.Id[prefix.Length..], System.Globalization.CultureInfo.InvariantCulture);
            })
            .ToArray();
        numbers.Should().Equal(Enumerable.Range(1, rules.Count));
    }
}
