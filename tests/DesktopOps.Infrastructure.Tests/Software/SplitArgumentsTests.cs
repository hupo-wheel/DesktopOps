using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class SplitArgumentsTests
{
    [Theory]
    [InlineData("/S /norestart", new[] { "/S", "/norestart" })]
    [InlineData("\"C:\\Program Files\\Demo\\setup.exe\" /S", new[] { @"C:\Program Files\Demo\setup.exe", "/S" })]
    [InlineData("\"\" /S", new[] { "", "/S" })]
    [InlineData("   /S   /qn  ", new[] { "/S", "/qn" })]
    [InlineData("\"a\\\"b\"", new[] { "a\"b" })]
    [InlineData("\"C:\\dir\\\\\"", new[] { @"C:\dir\" })]
    [InlineData("pre\"中 文\"post", new[] { "pre中 文post" })]
    [InlineData("\"路径 中文\\工具.exe\" \"参数 值\"", new[] { @"路径 中文\工具.exe", "参数 值" })]
    [InlineData("a\\\\b", new[] { @"a\\b" })]
    [InlineData("\"\"", new[] { "" })]
    [InlineData("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /MERGETASKS=!runcode /DIR=\"expand:{commonpf}\\Trae CN\"",
        new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/MERGETASKS=!runcode", "/DIR=expand:{commonpf}\\Trae CN" })]
    public void Splits_Windows_Command_Line_Lexemes(string input, string[] expected)
    {
        SoftwareInstallService.SplitArguments(input).Should().Equal(expected);
    }

    [Theory]
    [InlineData("\"abc\" d e", new[] { "abc", "d", "e" })]
    [InlineData("a\\\\b d\"e f\"g h", new[] { "a\\\\b", "de fg", "h" })]
    [InlineData("a\\\\\\\"b c d", new[] { "a\\\"b", "c", "d" })]
    [InlineData("a\\\\\\\\\"b c\" d e", new[] { "a\\\\b c", "d", "e" })]
    [InlineData("\"a\"\"b\"", new[] { "a\"b" })]
    [InlineData("\"a\tb\" c\td", new[] { "a\tb", "c", "d" })]
    [InlineData("\"\" ''", new[] { "", "''" })]
    public void Splits_Official_Microsoft_C_Rule_Examples(string input, string[] expected)
    {
        SoftwareInstallService.SplitArguments(input).Should().Equal(expected);
    }

    [Theory]
    [InlineData("a\"b\"\" c d")]
    [InlineData("\"\"\"")]
    public void Unclosed_Official_Examples_Are_Strictly_Rejected(string input)
    {
        var act = () => SoftwareInstallService.SplitArguments(input);
        act.Should().Throw<SoftwareCatalogException>().WithMessage("*未闭合*");
    }

    [Fact]
    public void Random_Arguments_RoundTrip_Through_Official_Quoting()
    {
        var random = new Random(20261230);
        var alphabet = new[] { 'a', 'b', 'Z', '0', '\\', '"', ' ', '\t', '中', '文' };
        for (var sample = 0; sample < 10_000; sample++)
        {
            var count = random.Next(1, 5);
            var expected = new string[count];
            for (var index = 0; index < count; index++)
            {
                var length = random.Next(0, 8);
                var builder = new System.Text.StringBuilder(length);
                for (var position = 0; position < length; position++)
                {
                    builder.Append(alphabet[random.Next(alphabet.Length)]);
                }

                expected[index] = builder.ToString();
            }

            var encoded = EncodeArguments(expected);
            SoftwareInstallService.SplitArguments(encoded).Should().Equal(expected, "编码：" + encoded);
        }
    }

    private static string EncodeArguments(IReadOnlyList<string> arguments)
        => string.Join(' ', arguments.Select(QuoteArgument));

    private static string QuoteArgument(string argument)
    {
        if (argument.Length == 0)
        {
            return "\"\"";
        }

        var needsQuotes = argument.Any(character => character is ' ' or '\t' or '"');
        if (!needsQuotes)
        {
            return argument;
        }

        var builder = new System.Text.StringBuilder("\"");
        for (var index = 0; index < argument.Length; index++)
        {
            var backslashes = 0;
            while (index < argument.Length && argument[index] == '\\')
            {
                backslashes++;
                index++;
            }

            if (index == argument.Length)
            {
                builder.Append('\\', backslashes * 2);
                break;
            }

            if (argument[index] == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1);
                builder.Append('"');
            }
            else
            {
                builder.Append('\\', backslashes);
                builder.Append(argument[index]);
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    [Theory]
    [InlineData("\"unterminated")]
    [InlineData("ok \"still open")]
    [InlineData("\"\"" + " \"odd")]
    public void Unclosed_Quotes_Throw_Catalog_Exception(string input)
    {
        var act = () => SoftwareInstallService.SplitArguments(input);
        act.Should().Throw<SoftwareCatalogException>().WithMessage("*未闭合*");
    }
}
