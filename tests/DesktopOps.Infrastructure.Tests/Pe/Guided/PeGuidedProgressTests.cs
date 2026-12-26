using System.Text;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe.Guided;

public sealed class DeploymentStageProgressTests
{
    [Fact]
    public void Progress_Advances_By_Stage_And_Only_Succeeds_At_100()
    {
        var progress = new DeploymentStageProgress();

        progress.Begin("G01.preflight-pe");
        var started = progress.Snapshot();
        started.StageNumber.Should().Be(1);
        started.CompletedStages.Should().Be(0);
        started.Percent.Should().Be(0);

        progress.Complete("G01.preflight-pe", countsAsDone: true);
        progress.Snapshot().Percent.Should().Be(5);

        progress.Begin("D08.format");
        progress.Complete("D08.format", countsAsDone: true);
        progress.Begin("D09.apply-image");
        progress.Snapshot().StageNumber.Should().Be(3);
        progress.Snapshot().Percent.Should().Be(10);

        progress.Detail("D09.apply-image", 50);
        progress.Snapshot().Percent.Should().Be(48);
        progress.Detail("D09.apply-image", 20);
        progress.Snapshot().Percent.Should().Be(48);
        progress.Detail("D09.apply-image", 100);
        progress.Snapshot().Percent.Should().Be(85);

        progress.Complete("D09.apply-image", countsAsDone: true);
        var afterApply = progress.Snapshot();
        afterApply.StageNumber.Should().Be(3);
        afterApply.CompletedStages.Should().Be(3);
        afterApply.Percent.Should().Be(85);
        afterApply.Succeeded.Should().BeFalse();

        progress.Complete("D12.unattend", countsAsDone: true);
        progress.Snapshot().Percent.Should().Be(99);

        progress.Succeed();
        var succeeded = progress.Snapshot();
        succeeded.StageNumber.Should().Be(8);
        succeeded.Percent.Should().Be(100);
        succeeded.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Blocked_Step_Freezes_Progress_And_Unknown_Step_Does_Not_Regress()
    {
        var progress = new DeploymentStageProgress();
        progress.Complete("D07.verify-layout", countsAsDone: true);
        progress.Complete("D08.format", countsAsDone: true);
        progress.Complete("D09.apply-image", countsAsDone: true);
        progress.Begin("D09b.drivers");
        var before = progress.Snapshot();

        progress.Complete("D09b.drivers", countsAsDone: false);
        progress.Complete("UNKNOWN.step", countsAsDone: true);
        var after = progress.Snapshot();

        after.Percent.Should().Be(before.Percent);
        after.StageNumber.Should().Be(4);
        after.CompletedStages.Should().Be(3);
        after.Percent.Should().Be(85);
    }
}

public sealed class PeGuidedProgressPresenterTests
{
    [Fact]
    public void Interactive_Running_Line_Is_Overwritten_By_Completed_Line()
    {
        var writes = new List<string>();
        var presenter = new PeGuidedProgressPresenter(
            writes.Add, () => 80, interactive: true, refreshInterval: TimeSpan.Zero);

        presenter.StepStarted("G01.preflight-pe", "环境校验（MiniNT 注册表）");
        presenter.StepCompleted(Step("G01.preflight-pe", "环境校验（MiniNT 注册表）"));
        presenter.StepStarted("D08.format", "格式化 Windows 分区");
        presenter.StepCompleted(Step("D08.format", "格式化 Windows 分区"));
        presenter.StepStarted("D09.apply-image", "应用 install 映像（DISM /Apply-Image）");

        var running = writes[^1];
        running.Should().StartWith("\r");
        running.Should().Contain("(3/8)");
        running.Should().Contain("10%");
        running.Should().Contain("正在执行：应用 install 映像");
        running.Should().Contain("实时约");
        running.Should().NotEndWith(Environment.NewLine);

        presenter.StepDetail(new StageStepProgress("D09.apply-image", 50, "DISM 应用映像"));

        var detail = writes[^1];
        detail.Should().StartWith("\r");
        detail.Should().Contain("48%");
        detail.Should().Contain("50.0%");
        detail.Should().Contain("00:");
        detail.Should().NotContain("实时约");

        presenter.StepCompleted(Step("D09.apply-image", "应用 install 映像（DISM /Apply-Image）"));

        var completed = writes[^1];
        completed.Should().StartWith("\r");
        completed.Should().Contain("85%");
        completed.Should().Contain("[完成]");
        completed.Should().Contain("D09.apply-image");
        completed.Should().EndWith(Environment.NewLine);
    }

    [Fact]
    public void Redirected_Output_Has_Only_Clean_Final_Lines()
    {
        var output = new StringBuilder();
        var presenter = new PeGuidedProgressPresenter(text => output.Append(text), () => 80, interactive: false);

        presenter.StepStarted("G01.preflight-pe", "环境校验（MiniNT 注册表）");
        output.ToString().Should().BeEmpty();
        presenter.StepCompleted(Step("G01.preflight-pe", "环境校验（MiniNT 注册表）"));
        presenter.Finish(succeeded: true, blocked: false);

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(2);
        lines.Should().OnlyContain(line => !line.Contains('\r'));
        lines[0].Should().Contain("[完成]").And.Contain("G01.preflight-pe");
        lines[1].Should().Contain("100%").And.Contain("部署链执行完成");
    }

    [Fact]
    public void Long_Titles_Are_Truncated_To_Window_Width()
    {
        var writes = new List<string>();
        var presenter = new PeGuidedProgressPresenter(
            writes.Add, () => 48, interactive: true, refreshInterval: TimeSpan.Zero);
        var title = "非常非常非常非常非常非常非常非常非常长的部署步骤标题";

        presenter.StepStarted("D09.apply-image", title);

        var line = writes[^1].TrimStart('\r');
        Cells(line).Should().BeLessOrEqualTo(47);
        line.Should().Contain("正在执行：");
        line.Should().NotContain(title);
    }

    [Fact]
    public void NonDism_Steps_Also_Refresh_With_Estimated_Percentage()
    {
        var writes = new List<string>();
        var presenter = new PeGuidedProgressPresenter(
            writes.Add, () => 80, interactive: true, refreshInterval: TimeSpan.Zero);

        presenter.StepStarted("D10.bcdboot", "写入 UEFI 引导（bcdboot，/s 指向 ESP）");
        presenter.RefreshForTest();

        var line = writes[^1];
        line.Should().StartWith("\r");
        line.Should().Contain("实时约");
        line.Should().Contain("00:");
        line.Should().Contain("正在执行：写入 UEFI 引导");
    }

    [Fact]
    public void Abort_Terminates_Open_Line_Only_Once()
    {
        var writes = new List<string>();
        var presenter = new PeGuidedProgressPresenter(
            writes.Add, () => 80, interactive: true, refreshInterval: TimeSpan.Zero);

        presenter.StepStarted("D09.apply-image", "应用 install 映像（DISM /Apply-Image）");
        presenter.Abort();
        presenter.Abort();

        writes.Should().HaveCount(2);
        writes[^1].Should().Be(Environment.NewLine);
    }

    private static StageStepResult Step(string id, string title)
        => new(id, title, "cmd", StageStepOutcome.Executed);

    private static int Cells(string text)
        => text.Sum(character => character > 127 ? 2 : 1);
}
