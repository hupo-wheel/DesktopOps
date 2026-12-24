namespace DesktopOps.Infrastructure.Paths;

/// <summary>DesktopOps 的机器级目录布局。</summary>
/// <param name="RootDirectory">根目录。</param>
/// <param name="LogDirectory">结构化日志目录。</param>
/// <param name="CacheRoot">镜像缓存根目录。</param>
public sealed record DesktopOpsPaths(
    string RootDirectory,
    string LogDirectory,
    string CacheRoot)
{
    /// <summary>创建默认目录布局；优先 ProgramData，其次 LocalAppData。</summary>
    /// <returns>目录布局。</returns>
    public static DesktopOpsPaths CreateDefault()
    {
        var baseDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            baseDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            baseDirectory = Path.GetTempPath();
        }

        var root = Path.Combine(baseDirectory, "DesktopOps");
        return new DesktopOpsPaths(
            root,
            Path.Combine(root, "logs"),
            Path.Combine(root, "cache", "images"));
    }

    /// <summary>本地离线包收件箱：由用户自行放入官方/授权安装包，不由程序内置或下载。</summary>
    public string InboxDirectory => Path.Combine(RootDirectory, "inbox");

    /// <summary>软件下载缓存目录（仅存放运行时下载的安装包，不随程序内置）。</summary>
    public string SoftwareCacheDirectory => Path.Combine(RootDirectory, "cache", "software");

    /// <summary>便携工具解压目录（如 Android Platform-Tools）。</summary>
    public string SoftwareToolsDirectory => Path.Combine(RootDirectory, "software-tools");

    /// <summary>设置文件路径。</summary>
    public string SettingsFilePath => Path.Combine(RootDirectory, "settings.json");

    /// <summary>配置包 staging 根目录；每个 {planId} 子目录为一个导出包。</summary>
    public string DeployDirectory => Path.Combine(RootDirectory, "deploy");

    /// <summary>部署计划（dry-run）工件目录；每个 {planId}.json 为一个计划。</summary>
    public string DeployPlansDirectory => Path.Combine(RootDirectory, "deploy-plans");

    /// <summary>PE 构建计划/报告工件目录；每个 {planId} 子目录含 plan.json 与 report.json。</summary>
    public string PeBuildsDirectory => Path.Combine(RootDirectory, "pe-builds");

    /// <summary>PE 引导注册计划/报告/状态目录（state.json 位于此根目录）。</summary>
    public string PeBootDirectory => Path.Combine(RootDirectory, "pe-boot");

    /// <summary>部署作业目录（每个 {jobId} 子目录含 job.json 与 deploy-plan.json）。</summary>
    public string JobsDirectory => Path.Combine(RootDirectory, "jobs");
}
