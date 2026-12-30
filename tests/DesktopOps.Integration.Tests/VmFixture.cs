using System.Globalization;
using System.Text.Json;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Remote;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Integration.Tests;

/// <summary>VM 集成测试共享夹具：设置、凭据、远程执行器与证据目录。</summary>
public sealed class VmFixture : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _caseGate = new();

    public VmFixture()
    {
        Settings = VmTestSettings.Load();
        RepositoryRoot = VmTestSettings.FindRepositoryRoot();
        if (!Settings.Enabled || !VmTestSettings.RunVmTestsRequested)
        {
            EvidenceDirectory = string.Empty;
            Executor = null!;
            return;
        }

        if (string.IsNullOrWhiteSpace(Settings.Host))
        {
            throw new InvalidOperationException(
                "已启用 TestSettings:VmEnabled，但未配置 VmHost。请在 tests/TestSettings.local.json 填写 VmHost，或设置环境变量 DESKTOPOPS_VM_HOST。");
        }

        EvidenceDirectory = Path.Combine(
            RepositoryRoot,
            "docs",
            "testing",
            "artifacts",
            DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(EvidenceDirectory);

        var credentialStore = new DpapiFileCredentialStore();
        if (!credentialStore.Exists(Settings.CredentialName))
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"未找到 DPAPI 凭据 '{Settings.CredentialName}'。请先运行 scripts\\vm-credential.ps1 -Name {Settings.CredentialName}（交互式登记，不写入仓库）。"));
        }

        var inner = new WinRmRemoteExecutor(
            new ProcessRunner(),
            new RemoteTarget(Settings.Host, Settings.Port),
            credentialStore,
            Settings.CredentialName);
        Executor = new RecordingRemoteExecutor(inner, EvidenceDirectory);

        File.WriteAllText(
            Path.Combine(EvidenceDirectory, "env.json"),
            JsonSerializer.Serialize(
                new
                {
                    settings = new { Settings.Host, Settings.Port, Settings.CredentialName },
                    machine = Environment.MachineName,
                    user = Environment.UserName,
                    os = Environment.OSVersion.ToString(),
                    capturedAt = DateTimeOffset.UtcNow
                },
                JsonOptions));
    }

    public VmTestSettings Settings { get; }

    public string RepositoryRoot { get; }

    public string EvidenceDirectory { get; }

    public RecordingRemoteExecutor Executor { get; }

    public string CliExecutablePath => Path.Combine(
        RepositoryRoot,
        "src",
        "DesktopOps.Cli",
        "bin",
        "Debug",
        "net10.0-windows10.0.22621.0",
        "DesktopOps.Cli.exe");

    public CaseScope BeginCase(string caseId, string title) => new(this, Executor, caseId, title);

    internal void AppendCase(object record)
    {
        lock (_caseGate)
        {
            File.AppendAllText(
                Path.Combine(EvidenceDirectory, "cases.jsonl"),
                JsonSerializer.Serialize(record) + Environment.NewLine);
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>VM 测试集合定义：同一集合串行执行。</summary>
[CollectionDefinition("Vm", DisableParallelization = true)]
public sealed class VmTestGroup : ICollectionFixture<VmFixture>
{
}
