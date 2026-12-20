using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class UserErrorCatalogTests
{
    [Theory]
    [InlineData("未找到可存放安装介质的非目标分区（需要至少 8.2 GB 可用空间）", "没有足够的空间存放安装文件")]
    [InlineData("尚未获取镜像：请先在第 2 步完成镜像获取与索引选择。", "还缺少必要的选择")]
    [InlineData("FirPE 载体缺少 BOOT\\11PEX64.WIM", "安装环境文件不可用")]
    [InlineData("拒绝访问：需要管理员权限", "权限不足")]
    [InlineData("检测到他人 bootsequence，拒绝覆盖", "开机启动项存在冲突")]
    [InlineData("暂存目录必须在系统盘", "临时安装目录不可用")]
    [InlineData("ISO 内未找到 sources\\install.wim 或 sources\\install.esd", "找不到安装镜像文件")]
    public void FromFailure_Classifies_KnownFailures(string detail, string expectedTitle)
    {
        var card = UserErrorCatalog.FromFailure(detail);

        card.Title.Should().Be(expectedTitle);
        card.Cause.Should().NotBeNullOrWhiteSpace();
        card.Impact.Should().NotBeNullOrWhiteSpace();
        card.Suggestion.Should().NotBeNullOrWhiteSpace();
        card.Detail.Should().Be(detail);
    }

    [Fact]
    public void FromFailure_Unknown_UsesSafeFallback()
    {
        var card = UserErrorCatalog.FromFailure("something unexpected");

        card.Title.Should().Be("安装准备没有完成");
        card.Detail.Should().Be("something unexpected");
        card.Impact.Should().Contain("你的文件和原系统都是安全的");
    }

    [Theory]
    [InlineData("注册一次性 PE 引导", "设置重启后自动安装")]
    [InlineData("PE 内会执行部署链", "自动安装环境 内会执行部署链")]
    [InlineData("确认串不匹配", "核对码不匹配")]
    [InlineData("正在写入 WIM 映像", "正在写入 系统映像文件 映像")]
    public void Translate_Replaces_TechnicalTerms(string input, string expected)
        => NoviceTerminology.Translate(input).Should().Be(expected);

    [Fact]
    public void Translate_Empty_ReturnsEmpty()
        => NoviceTerminology.Translate(null).Should().BeEmpty();
}
