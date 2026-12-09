using DesktopOps.Core.Deployment;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Deployment;

public sealed class EspSelectorTests
{
    [Fact]
    public void Single_Candidate_Is_Auto_Selected()
    {
        var candidate = Candidate(0, 2);

        var result = EspSelector.Select([candidate]);

        result.Kind.Should().Be(EspSelectionKind.AutoSelected);
        result.Selected.Should().Be(candidate);
        result.Candidates.Should().HaveCount(1);
    }

    [Fact]
    public void Zero_Candidates_Is_Blocked_No_Candidate()
    {
        var result = EspSelector.Select([]);

        result.Kind.Should().Be(EspSelectionKind.NoCandidate);
        result.Selected.Should().BeNull();
        result.Message.Should().Contain("未发现合法 ESP");
    }

    [Fact]
    public void Multiple_Candidates_Require_User_And_Never_Auto_Pick()
    {
        var first = Candidate(0, 1);
        var second = Candidate(0, 4);

        var result = EspSelector.Select([first, second]);

        result.Kind.Should().Be(EspSelectionKind.NeedsUserSelection);
        result.Selected.Should().BeNull("多候选分支禁止自动挑选，必须断言未产生自动选择");
        result.Candidates.Should().HaveCount(2);
        result.Message.Should().Contain("禁止自动挑选");
    }

    [Fact]
    public void User_Choice_Outside_Candidates_Is_Rejected()
    {
        var act = () => EspSelector.SelectByUser([Candidate(0, 1)], 0, 9);

        act.Should().Throw<ArgumentException>().WithMessage("*不在候选列表*");
    }

    [Fact]
    public void User_Choice_Inside_Candidates_Is_Accepted()
    {
        var result = EspSelector.SelectByUser([Candidate(0, 1), Candidate(0, 4)], 0, 4);

        result.Kind.Should().Be(EspSelectionKind.UserSelected);
        result.Selected!.PartitionNumber.Should().Be(4);
    }

    private static EspCandidate Candidate(int disk, int partition)
        => new(disk, partition, 300L * 1024 * 1024, "FAT32", true);
}
