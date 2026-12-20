namespace DesktopOps.Infrastructure.Deployment;

/// <summary>「说人话 + 给按钮」错误卡片：标题（发生了什么）、原因、影响、修复建议与技术细节。</summary>
/// <param name="Title">标题：发生了什么。</param>
/// <param name="Cause">一句话原因（用户视角）。</param>
/// <param name="Impact">影响说明：有没有动过电脑。</param>
/// <param name="Suggestion">修复建议（主按钮对应的动作说明）。</param>
/// <param name="Detail">技术细节（折叠展示，供专家排障）。</param>
public sealed record UserErrorCard(
    string Title,
    string Cause,
    string Impact,
    string Suggestion,
    string Detail);

/// <summary>把技术错误文本翻译成新手可读的「说人话」错误卡片（纯函数，供单测）。</summary>
public static class UserErrorCatalog
{
    private const string NoChangeImpact = "还没有做任何改动，你的文件和原系统都是安全的。";

    /// <summary>按错误文本归类为错误卡片；无法归类时使用通用安全卡片（仍保留原始细节）。</summary>
    /// <param name="detail">技术错误文本。</param>
    /// <returns>错误卡片。</returns>
    public static UserErrorCard FromFailure(string detail)
    {
        var text = detail?.Trim() ?? string.Empty;

        if (ContainsAny(text, "未找到可存放安装介质", "非目标分区", "可用空间"))
        {
            return new UserErrorCard(
                "没有足够的空间存放安装文件",
                "除了要安装系统的分区外，找不到能放下安装镜像的其他分区（需要镜像大小再加约 0.5 GB 余量）。",
                NoChangeImpact,
                "请准备一个空闲的数据分区或外接硬盘，然后重试。",
                text);
        }

        if (ContainsAny(text, "尚未获取镜像", "尚未选择映像", "尚未完成本机磁盘探测", "尚未选择目标磁盘", "还缺少"))
        {
            return new UserErrorCard(
                "还缺少必要的选择",
                "还没有选好要安装的系统或要装到的分区。",
                NoChangeImpact,
                "请回到向导完成「选系统」和「装到哪」两步后再试。",
                text);
        }

        if (ContainsAny(text, "FirPE", "载体", "BOOT.SDI", "11PEX64", "安装环境"))
        {
            return new UserErrorCard(
                "安装环境文件不可用",
                "找不到或无法识别 FirPE 安装环境（需要含 BOOT\\11PEX64.WIM 的解压目录，或完整的 FirPE ISO）。",
                NoChangeImpact,
                "请检查安装环境路径后重试，或重新选择 FirPE 来源。",
                text);
        }

        if (ContainsAny(text, "管理员", "提权", "拒绝访问", "Access is denied"))
        {
            return new UserErrorCard(
                "权限不足",
                "这一步需要管理员权限才能完成。",
                NoChangeImpact,
                "请关闭程序，右键选择“以管理员身份运行”后再试。",
                text);
        }

        if (ContainsAny(text, "bootsequence", "ramdisk", "BCD", "引导冲突", "启动项"))
        {
            return new UserErrorCard(
                "开机启动项存在冲突",
                "电脑里已有一个待执行的一次性启动项，或引导配置指向别处，本程序不会擅自覆盖。",
                "开机启动项尚未被修改，重启后仍会进入当前系统。",
                "在“高级设置”中勾选“覆盖冲突”后重试，或先取消其他程序的引导设置。",
                text);
        }

        if (ContainsAny(text, "暂存", "staging", "DesktopOpsPE"))
        {
            return new UserErrorCard(
                "临时安装目录不可用",
                "存放安装文件的目录被占用、空间不足或不在系统盘。",
                NoChangeImpact,
                "请清理该目录或确认它在系统盘后重试。",
                text);
        }

        if (ContainsAny(text, "ISO", "镜像文件不存在", "镜像源文件不存在", "未找到 sources"))
        {
            return new UserErrorCard(
                "找不到安装镜像文件",
                "指定的系统镜像不存在，或 ISO 中没有可用的系统安装文件。",
                NoChangeImpact,
                "请回到「选系统」重新选择镜像文件。",
                text);
        }

        return new UserErrorCard(
            "安装准备没有完成",
            "准备安装环境时遇到问题，暂时无法继续。",
            NoChangeImpact,
            "请展开下方技术细节查看原因，处理后点击重试。",
            text);
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>新手界面术语翻译表：把技术词替换为日常说法（纯函数，供单测）。</summary>
public static class NoviceTerminology
{
    private static readonly (string Technical, string Friendly)[] Terms =
    [
        ("注册一次性 PE 引导", "设置重启后自动安装"),
        ("四要素确认串", "核对码"),
        ("Secure Boot", "安全启动"),
        ("BootSequence", "一次性启动项"),
        ("bootsequence", "一次性启动项"),
        ("Apply-Image", "写入系统文件"),
        ("unattend.xml", "自动安装配置文件"),
        ("BOOT.SDI", "启动引导文件"),
        ("install.wim", "系统映像文件"),
        ("install.esd", "系统映像文件"),
        ("diskpart", "清空此分区并写入新系统"),
        ("dry-run", "模拟检查（不改动电脑）"),
        ("BitLocker", "磁盘加密"),
        ("payload", "安装助手"),
        ("staging", "临时安装文件"),
        ("WinPE", "自动安装环境"),
        ("FirPE", "自动安装环境"),
        ("SHA256", "文件校验码"),
        ("ramdisk", "启动引导文件"),
        ("Legacy", "传统启动"),
        ("确认串", "核对码"),
        ("判别串", "分区名称"),
        ("暂存目录", "临时安装文件"),
        ("UEFI", "新式启动"),
        ("WIM", "系统映像文件"),
        ("ESD", "系统映像文件"),
        ("ESP", "开机引导分区"),
        ("BCD", "开机启动项"),
        ("ISO", "系统镜像文件"),
        ("PE", "自动安装环境"),
        ("哈希", "文件校验码"),
        ("指纹", "文件校验码"),
        ("演练", "模拟检查"),
        ("卷标", "分区名称"),
        ("注入", "写入安装助手"),
        ("Hook", "自动触发"),
        ("hook", "自动触发")
    ];

    /// <summary>把一句话中的技术术语替换为新手说法（按词长优先匹配）。</summary>
    /// <param name="text">原始文本。</param>
    /// <returns>替换后的文本；空输入原样返回。</returns>
    public static string Translate(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;
        foreach (var (technical, friendly) in Terms)
        {
            result = result.Replace(technical, friendly, StringComparison.Ordinal);
        }

        return result;
    }
}
