using System.Text;

namespace DesktopOps.Infrastructure.Tests.Imaging;

/// <summary>合成最小 WIM：208 字节文件头 + 尾部 UTF-16LE XML 资源。</summary>
internal static class SyntheticWim
{
    public const string TwoImageXml =
        "<WIM><IMAGE INDEX=\"2\"><NAME>Windows 11 Pro</NAME><DESCRIPTION>Pro</DESCRIPTION>" +
        "<TOTALBYTES>200</TOTALBYTES><WINDOWS><ARCH>9</ARCH><EDITIONID>Professional</EDITIONID>" +
        "<VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>22631</BUILD></VERSION></WINDOWS>" +
        "<LANGUAGES><LANGUAGE>zh-CN</LANGUAGE><DEFAULT>zh-CN</DEFAULT></LANGUAGES></IMAGE>" +
        "<IMAGE INDEX=\"1\"><NAME>Windows 11 Education</NAME><WINDOWS><ARCH>9</ARCH>" +
        "<EDITIONID>Education</EDITIONID></WINDOWS></IMAGE></WIM>";

    public static string Create(
        TestWorkspace workspace,
        string relativePath = "sources/install.wim",
        string xml = TwoImageXml,
        bool validHeader = true,
        bool includeXml = true)
    {
        var path = Path.Combine(workspace.Root, relativePath.Replace('/', '\\'));
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);

        using var stream = File.Create(path);
        var header = new byte[208];
        if (validHeader)
        {
            "MSWIM\0\0\0"u8.CopyTo(header);
        }

        stream.Write(header);
        stream.Write(new byte[256]);
        if (includeXml)
        {
            stream.Write(Encoding.Unicode.GetBytes(xml));
            stream.Write(new byte[64]);
        }

        return path;
    }
}
