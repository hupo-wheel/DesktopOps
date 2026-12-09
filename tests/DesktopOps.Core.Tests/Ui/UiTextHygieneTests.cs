using System.Text.RegularExpressions;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Ui;

public sealed partial class UiTextHygieneTests
{
    private const string CjkPattern = "[\u3000-\u303F\u4E00-\u9FFF\uFF00-\uFFEF]";

    [Theory]
    [InlineData("Views/DomainJoinStepPage.xaml")]
    [InlineData("Views/NetworkConfigStepPage.xaml")]
    public void Xaml_Pages_Use_Resource_Keys_Instead_Of_Literal_Chinese(string relativePath)
    {
        var content = File.ReadAllText(TestPaths.AppSource(relativePath));
        var withoutComments = Regex.Replace(content, "<!--[\\s\\S]*?-->", string.Empty);

        Regex.IsMatch(withoutComments, CjkPattern).Should().BeFalse();
    }

    [Theory]
    [InlineData("ViewModels/DomainJoinStepViewModel.cs")]
    [InlineData("ViewModels/NetworkConfigStepViewModel.cs")]
    public void View_Models_Keep_Chinese_Out_Of_Code(string relativePath)
    {
        var content = File.ReadAllText(TestPaths.AppSource(relativePath));
        var withoutBlockComments = Regex.Replace(content, "/\\*[\\s\\S]*?\\*/", string.Empty);
        var withoutLineComments = Regex.Replace(withoutBlockComments, "//[^\\n]*", string.Empty);

        Regex.IsMatch(withoutLineComments, CjkPattern).Should().BeFalse();
    }
}
