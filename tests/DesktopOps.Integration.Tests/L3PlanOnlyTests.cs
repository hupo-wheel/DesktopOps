namespace DesktopOps.Integration.Tests;

/// <summary>L3 不可逆用例占位：P4-A 仅保留计划，真实执行留待 P4-C 逐条审批。</summary>
public sealed class L3PlanOnlyTests
{
    [Fact(Skip = "P4-C 实装：分区/格式化为不可逆操作，P4-A 只生成计划")]
    [Trait("Tier", "L3")]
    public void L3_01_Partition_And_Format_Plan_Only()
    {
    }

    [Fact(Skip = "P4-C 实装：Apply-Image 覆盖系统盘为不可逆操作，P4-A 只生成计划")]
    [Trait("Tier", "L3")]
    public void L3_02_Apply_Image_Plan_Only()
    {
    }

    [Fact(Skip = "P4-C 实装：BCD/WinRE 修改为不可逆操作，P4-A 只生成计划")]
    [Trait("Tier", "L3")]
    public void L3_03_Bcd_WinRe_Plan_Only()
    {
    }
}
