using System.Text.Json;
using DesktopOps.Core.Logging;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Logging;

public sealed class LogRedactorTests
{
    [Fact]
    public void Redacts_Url_UserInfo_With_Hash_Marker()
    {
        var redacted = LogRedactor.RedactText("https://alice:url-pass@example.test/path");

        redacted.Should().NotContain("alice").And.NotContain("url-pass");
        redacted.Should().MatchRegex(@"https://<redacted:sha256:[0-9a-f]{12}>@example\.test/path");
    }

    [Fact]
    public void Redacts_Nested_Properties_Dictionaries_And_JsonElements()
    {
        using var document = JsonDocument.Parse("""{"url":"https://u:p@h","password":"nested-json-secret","items":[{"token":"tok-1"}]}""");
        var entry = LogEntry.Create(
            LogLevel.Information,
            "nested",
            properties: new Dictionary<string, object?>
            {
                ["outer"] = new Dictionary<string, object?>
                {
                    ["password"] = "nested-dict-secret",
                    ["safe"] = "https://user:pass@example.test"
                },
                ["json"] = document.RootElement.Clone()
            });

        var redacted = LogRedactor.Redact(entry);
        var serialized = JsonSerializer.Serialize(redacted);

        serialized.Should().NotContain("nested-dict-secret")
            .And.NotContain("nested-json-secret")
            .And.NotContain("tok-1")
            .And.NotContain("user:pass")
            .And.NotContain("u:p");
        var redactedJson = JsonSerializer.Serialize(redacted.Properties);
        redactedJson.Should().Contain("redacted:sha256:");
    }

    [Fact]
    public void RedactAndTruncate_Redacts_Secret_Crossing_Truncate_Boundary()
    {
        var text = new string('a', 3940) + " password=\"" + new string('s', 100) + "\" tail";

        var redacted = LogRedactor.RedactAndTruncate(text, 4000);

        redacted.Should().NotBeNull();
        redacted!.Length.Should().BeLessThanOrEqualTo(4000);
        redacted.Should().NotContain("ssss").And.NotContain("password=\"");
        redacted.Should().Contain("<redacted:sha256:");
    }
}
