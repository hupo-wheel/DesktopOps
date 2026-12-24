using DesktopOps.Core.Software;

namespace DesktopOps.Infrastructure.Software;

/// <summary>尚未接入软件源时的目录占位实现。</summary>
public sealed class UnconfiguredSoftwareCatalogProvider : ISoftwareCatalogProvider
{
    private const string UnavailableMessage = "对接接口已预留，尚未接入软件源（支持后续接入清单源或 winget 提供程序）。";

    public Task<SoftwareCatalogResult> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SoftwareCatalogResult(false, UnavailableMessage, Array.Empty<SoftwareCatalogItem>()));
    }
}

/// <summary>尚未接入安装后端时的软件安装占位实现。</summary>
public sealed class UnconfiguredSoftwareInstallService : ISoftwareInstallService
{
    public Task<SoftwareInstallResult> InstallAsync(
        SoftwareInstallRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SoftwareInstallResult(false, "软件安装对接接口尚未接入，本次未执行任何安装操作。"));
    }

    /// <inheritdoc />
    public Task<SoftwareInstallResult> InstallSelectionAsync(
        SoftwareSelectionRequest request,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SoftwareInstallResult(false, "软件安装对接接口尚未接入，本次未执行任何安装操作。"));
    }

    /// <inheritdoc />
    public Task<SoftwareDownloadResult> DownloadPackageAsync(
        string packageId,
        string? userProvidedFile = null,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SoftwareDownloadResult(false, "软件下载对接接口尚未接入，本次未执行任何下载操作。")
        {
            PackageId = packageId
        });
    }

    /// <inheritdoc />
    public Task<SoftwareStepResult> InstallPackageAsync(
        string packageId,
        string? downloadedPath = null,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SoftwareStepResult(
            packageId,
            packageId,
            Succeeded: false,
            Skipped: false,
            RebootRequired: false,
            "软件安装对接接口尚未接入，本次未执行任何安装操作。"));
    }
}
