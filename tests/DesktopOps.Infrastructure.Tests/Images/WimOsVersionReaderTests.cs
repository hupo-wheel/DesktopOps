using System.Text;
using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class WimOsVersionReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-osver-" + Guid.NewGuid().ToString("N"));

    public WimOsVersionReaderTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>构造假 install.wim：WIM 头部 + 资源填充 + 尾部 XML（与真实 DISM/wimlib 布局一致）。</summary>
    private string WriteWim(string xml, byte[]? xmlTrailer = null, bool utf16 = true)
    {
        var header = new byte[0xD0];
        Encoding.ASCII.GetBytes("MSWIM\0\0\0").CopyTo(header, 0);

        var xmlBytes = utf16
            ? [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(xml + "\0\0")]
            : Encoding.UTF8.GetBytes(xml);

        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".wim");
        using var stream = File.Create(path);
        stream.Write(header);
        stream.Write(new byte[1024]);
        stream.Write(xmlBytes);
        if (xmlTrailer is not null)
        {
            stream.Write(xmlTrailer);
        }

        return path;
    }

    [Fact]
    public void Reads_Windows7_Version()
    {
        var path = WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><ARCH>9</ARCH><VERSION><MAJOR>6</MAJOR><MINOR>1</MINOR>"
            + "<BUILD>7601</BUILD><SPLEVEL>1</SPLEVEL></VERSION></WINDOWS>"
            + "<NAME>Windows 7 PROFESSIONAL</NAME><DISPLAYNAME>Windows 7 Professional</DISPLAYNAME></IMAGE></WIM>");

        var info = WimOsVersionReader.TryRead(path);

        info.Should().NotBeNull();
        info!.Major.Should().Be(6);
        info.Minor.Should().Be(1);
        info.Build.Should().Be(7601);
        info.FriendlyName.Should().Be("Windows 7");
        info.VersionText.Should().Be("6.1.7601");
        info.IsLegacyCpuWarning.Should().BeTrue();
        info.IsWin7.Should().BeTrue();
        info.CpuWarningMessage.Should().Contain("USB 3.0").And.Contain("NVMe").And.Contain("CSM");
        info.IsUnsupportedLegacy.Should().BeFalse();
        info.DisplayName.Should().Be("Windows 7 Professional");
    }

    [Fact]
    public void Reads_Windows81_Version()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><TOTALBYTES>1</TOTALBYTES><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>6</MAJOR><MINOR>3</MINOR>"
            + "<BUILD>9600</BUILD></VERSION></WINDOWS><DISPLAYNAME>Windows 8.1 Pro</DISPLAYNAME></IMAGE></WIM>"));

        info!.FriendlyName.Should().Be("Windows 8.1");
        info.VersionText.Should().Be("6.3.9600");
        info.IsLegacyCpuWarning.Should().BeTrue();
        info.CpuWarningMessage.Should().Contain("锐龙").And.Contain("酷睿 8 代").And.Contain("没有驱动程序");
    }

    [Fact]
    public void Reads_Windows11_Version()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR>"
            + "<BUILD>28000</BUILD></VERSION></WINDOWS><DISPLAYNAME>Windows 11 Pro</DISPLAYNAME></IMAGE></WIM>"));

        info!.FriendlyName.Should().Be("Windows 11");
        info.IsLegacyCpuWarning.Should().BeFalse();
        info.IsUnsupportedLegacy.Should().BeFalse();
        info.CpuWarningMessage.Should().BeNull();
    }

    [Fact]
    public void Xp_Version_Is_Unsupported_Legacy()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>5</MAJOR><MINOR>1</MINOR>"
            + "<BUILD>2600</BUILD></VERSION></WINDOWS><NAME>Windows XP</NAME></IMAGE></WIM>"));

        info!.FriendlyName.Should().Be("Windows XP");
        info.IsUnsupportedLegacy.Should().BeTrue();
        info.IsLegacyCpuWarning.Should().BeFalse();
        info.UnsupportedInstallMessage.Should().Contain("不能安装");
    }

    [Fact]
    public void Version_Directly_Under_Windows_Is_Accepted()
    {
        // 兼容回退：个别工具生成的 XML 不带 <VERSION> 包裹。
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><MAJOR>6</MAJOR><MINOR>2</MINOR>"
            + "<BUILD>9200</BUILD></WINDOWS></IMAGE></WIM>"));

        info!.FriendlyName.Should().Be("Windows 8");
        info.IsLegacyCpuWarning.Should().BeTrue();
    }

    [Fact]
    public void Xml_Followed_By_Trailing_Binary_Is_Still_Parsed()
    {
        // 真实布局中 XML 之后还有偏移表/完整性表等二进制数据。
        var trailer = new byte[256];
        Random.Shared.NextBytes(trailer);
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>6</MAJOR><MINOR>1</MINOR>"
            + "<BUILD>7601</BUILD></VERSION></WINDOWS><NAME>Windows 7</NAME></IMAGE></WIM>",
            trailer));

        info!.Major.Should().Be(6);
        info.Minor.Should().Be(1);
    }

    [Fact]
    public void Utf8_Xml_Is_Parsed()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR>"
            + "<BUILD>19045</BUILD></VERSION></WINDOWS><NAME>Windows 10 Pro</NAME></IMAGE></WIM>",
            utf16: false));

        info!.FriendlyName.Should().Be("Windows 10");
        info.Build.Should().Be(19045);
    }

    [Fact]
    public void Missing_Xml_Returns_Null()
    {
        var header = new byte[0xD0];
        Encoding.ASCII.GetBytes("MSWIM\0\0\0").CopyTo(header, 0);
        var path = Path.Combine(_root, "no-xml.wim");
        File.WriteAllBytes(path, [.. header, .. new byte[2048]]);

        WimOsVersionReader.TryRead(path).Should().BeNull();
    }

    [Fact]
    public void Non_Wim_File_Returns_Null()
    {
        var path = Path.Combine(_root, "not-wim.bin");
        File.WriteAllText(path, "<WIM><IMAGE><WINDOWS><MAJOR>6</MAJOR><MINOR>1</MINOR></WINDOWS></IMAGE></WIM>");

        WimOsVersionReader.TryRead(path).Should().BeNull();
    }

    [Fact]
    public void Missing_File_Returns_Null()
        => WimOsVersionReader.TryRead(Path.Combine(_root, "missing.wim")).Should().BeNull();

    [Fact]
    public void Server_Image_Is_Detected_By_Name()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR>"
            + "<BUILD>20348</BUILD></VERSION></WINDOWS>"
            + "<NAME>Windows Server 2022 Datacenter</NAME></IMAGE></WIM>"));

        info.Should().NotBeNull();
        info!.IsServer.Should().BeTrue();
    }

    [Fact]
    public void Server_Image_Is_Detected_By_Edition_Id()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR>"
            + "<BUILD>20348</BUILD></VERSION><EDITIONID>ServerStandard</EDITIONID><INSTALLATIONTYPE>Server</INSTALLATIONTYPE>"
            + "</WINDOWS><NAME>Microsoft Windows Operating System</NAME></IMAGE></WIM>"));

        info!.IsServer.Should().BeTrue();
    }

    [Fact]
    public void Multi_Image_Wim_With_Server_Second_Image_Is_Server()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR>"
            + "<BUILD>22000</BUILD></VERSION></WINDOWS><NAME>Windows 11 Pro</NAME></IMAGE>"
            + "<IMAGE INDEX=\"2\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR>"
            + "<BUILD>20348</BUILD></VERSION></WINDOWS><NAME>Windows Server 2022 Standard</NAME></IMAGE></WIM>"));

        info!.IsServer.Should().BeTrue();
    }

    [Fact]
    public void Client_Image_Is_Not_Server()
    {
        var info = WimOsVersionReader.TryRead(WriteWim(
            "<WIM><IMAGE INDEX=\"1\"><WINDOWS><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR>"
            + "<BUILD>28000</BUILD></VERSION></WINDOWS><DISPLAYNAME>Windows 11 Pro</DISPLAYNAME></IMAGE></WIM>"));

        info!.IsServer.Should().BeFalse();
    }
}
