using System.Globalization;
using System.Security.Cryptography;
using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Security;

/// <summary>BCD 授权签名/信任锚失败（fail-closed：无降级为无保护密钥、无自动接受旧口令分支）。</summary>
public sealed class BcdApprovalException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">错误说明。</param>
    public BcdApprovalException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">错误说明。</param>
    /// <param name="innerException">内部异常。</param>
    public BcdApprovalException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>把本机信任公钥复制到暂存目录并收紧 ACL 的抽象（测试可替换）。</summary>
public interface IBcdTrustAnchorStager
{
    /// <summary>确保持久信任公钥存在（必要时创建 CNG 密钥并可能弹出 ForceHighProtection 确认），再写入暂存固定路径并收紧 ACL。</summary>
    /// <param name="stagingDirectory">暂存根目录。</param>
    /// <param name="parentWindowHandle">CNG 确认弹窗父窗口句柄（0 表示无父窗口）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>暂存后的信任公钥路径。</returns>
    Task<string> EnsureAndStageTrustAnchorAsync(
        string stagingDirectory,
        nint parentWindowHandle,
        CancellationToken cancellationToken = default);

    /// <summary>将已存在的本机信任公钥写入暂存目录固定路径 security\bcd-trust-v1.pub 并收紧 ACL。</summary>
    /// <param name="stagingDirectory">暂存根目录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>暂存后的信任公钥路径。</returns>
    Task<string> StageTrustAnchorAsync(string stagingDirectory, CancellationToken cancellationToken = default);
}

/// <summary>BCD 授权签名保护模式：人工模式保留 ForceHighProtection 弹窗，自动模式使用无 UI 的机器密钥。</summary>
public enum BcdApprovalProtectionMode
{
    /// <summary>人工模式：建钥/签名弹出 Windows 安全中心高保护确认。</summary>
    Interactive,

    /// <summary>自动模式：不可导出机器密钥直接签名，不弹窗、无需人工输入。</summary>
    Unattended
}

/// <summary>CNG BCD 授权建钥策略（纯工厂：便于单测断言 ForceHighProtection / NoExport / MachineKey）。</summary>
public static class CngBcdApprovalKeyPolicy
{
    /// <summary>人工模式固定机器密钥名。</summary>
    public const string KeyName = "DesktopOps-BcdApproval-v1";

    /// <summary>自动模式固定机器密钥名（与人工模式隔离）。</summary>
    public const string UnattendedKeyName = "DesktopOps-BcdApproval-Auto-v1";

    /// <summary>固定保护级别（保持与 <see cref="CreateParameters"/> 一致，便于审计断言）。</summary>
    public const CngUIProtectionLevels ProtectionLevel = CngUIProtectionLevels.ForceHighProtection;

    /// <summary>获取指定模式的密钥名。</summary>
    public static string GetKeyName(BcdApprovalProtectionMode mode)
        => mode == BcdApprovalProtectionMode.Unattended ? UnattendedKeyName : KeyName;

    /// <summary>创建人工模式建钥参数（ForceHighProtection 弹窗）。</summary>
    /// <param name="parentWindowHandle">弹窗父窗口句柄（0 表示无父窗口）。</param>
    /// <returns>建钥参数。</returns>
    public static CngKeyCreationParameters CreateParameters(nint parentWindowHandle) => new()
    {
        ExportPolicy = CngExportPolicies.None,
        KeyCreationOptions = CngKeyCreationOptions.MachineKey,
        KeyUsage = CngKeyUsages.Signing,
        Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
        UIPolicy = new CngUIPolicy(
            ProtectionLevel,
            "DesktopOps BCD 覆盖授权",
            "为即将格式化目标分区并重建引导的部署计划签发一次性 BCD 授权信封。",
            "DesktopOps BCD 授权",
            "DesktopOps BCD 授权确认"),
        ParentWindowHandle = parentWindowHandle
    };

    /// <summary>创建自动模式建钥参数：无 UI、不可导出、机器范围。</summary>
    /// <returns>建钥参数。</returns>
    public static CngKeyCreationParameters CreateUnattendedParameters() => new()
    {
        ExportPolicy = CngExportPolicies.None,
        KeyCreationOptions = CngKeyCreationOptions.MachineKey,
        KeyUsage = CngKeyUsages.Signing,
        Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
        UIPolicy = null,
        ParentWindowHandle = 0
    };
}

/// <summary>CNG 签名请求。</summary>
/// <param name="Context">计划绑定上下文。</param>
/// <param name="ParentWindowHandle">CNG 确认弹窗父窗口句柄（0 表示无父窗口）。</param>
/// <param name="Validity">有效期（缺省为本模式上限：人工 10 分钟、无人值守 45 分钟）。</param>
public sealed record CngBcdApprovalRequest(
    BcdApprovalContext Context,
    nint ParentWindowHandle,
    TimeSpan? Validity = null);

/// <summary>CNG 签名结果。</summary>
/// <param name="Token">BCDSIG-v1 签名信封。</param>
/// <param name="KeyId">签名公钥 keyId。</param>
/// <param name="Payload">信封负载。</param>
/// <param name="TrustFilePath">本机信任公钥路径。</param>
public sealed record CngBcdApprovalResult(
    string Token,
    string KeyId,
    BcdApprovalPayload Payload,
    string TrustFilePath);

/// <summary>本机 CNG BCD 授权签发与信任锚管理（私钥不可导出、MachineKey、ForceHighProtection 弹窗确认）。</summary>
public sealed class CngBcdApprovalService : IBcdTrustAnchorStager, IDisposable
{
    private static readonly CngProvider KeyProvider = CngProvider.MicrosoftSoftwareKeyStorageProvider;

    private readonly IProcessRunner _runner;
    private readonly Func<DateTimeOffset> _clock;
    private readonly BcdApprovalProtectionMode _mode;
    private readonly string _trustFilePath;
    private readonly string _trustDirectory;
    private readonly SemaphoreSlim _trustGate = new(1, 1);
    private bool _disposed;

    /// <summary>按默认机器目录创建服务（信任公钥位于 &lt;DesktopOpsPaths.RootDirectory&gt;\security\bcd-trust-v1.pub）。</summary>
    /// <param name="runner">进程执行器（icacls 经此）。</param>
    /// <param name="paths">目录布局。</param>
    /// <param name="clock">时钟（测试注入）。</param>
    public CngBcdApprovalService(
        IProcessRunner runner,
        DesktopOpsPaths paths,
        Func<DateTimeOffset>? clock = null,
        BcdApprovalProtectionMode mode = BcdApprovalProtectionMode.Interactive)
        : this(
            runner,
            Path.Combine(
                paths.RootDirectory,
                BcdTrustAnchorStore.TrustRelativeDirectory,
                mode == BcdApprovalProtectionMode.Unattended
                    ? BcdTrustAnchorStore.AutoTrustFileName
                    : BcdTrustAnchorStore.TrustFileName),
            clock,
            mode)
    {
        ArgumentNullException.ThrowIfNull(paths);
    }

    /// <summary>按显式信任公钥路径创建服务。</summary>
    /// <param name="runner">进程执行器（icacls 经此）。</param>
    /// <param name="trustFilePath">本机信任公钥路径。</param>
    /// <param name="clock">时钟（测试注入）。</param>
    public CngBcdApprovalService(
        IProcessRunner runner,
        string trustFilePath,
        Func<DateTimeOffset>? clock = null,
        BcdApprovalProtectionMode mode = BcdApprovalProtectionMode.Interactive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustFilePath);
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _mode = mode;
        _trustFilePath = Path.GetFullPath(trustFilePath);
        _trustDirectory = Path.GetDirectoryName(_trustFilePath)
            ?? throw new ArgumentException("信任公钥路径没有父目录。", nameof(trustFilePath));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>本机信任公钥路径。</summary>
    public string TrustFilePath => _trustFilePath;

    /// <summary>
    /// 本模式签发信封的有效期上限：无人值守机器密钥需覆盖「一次性重启 + PE 载入 ramdisk」耗时，
    /// 人工密钥保持短窗口。
    /// </summary>
    private TimeSpan SigningValidityCap => _mode == BcdApprovalProtectionMode.Unattended
        ? BcdApprovalEnvelope.UnattendedMaxValidity
        : BcdApprovalEnvelope.MaxValidity;

    /// <summary>签发一次性 BCD 授权信封（建钥/使用受 ForceHighProtection 保护；失败一律抛 <see cref="BcdApprovalException"/>）。</summary>
    /// <param name="request">签名请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>签名结果。</returns>
    public async Task<CngBcdApprovalResult> SignAsync(
        CngBcdApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var signed = await Task.Run(() => SignCore(request, cancellationToken), cancellationToken).ConfigureAwait(false);
        await EnsureTrustFileAndAclAsync(signed.PublicKeyBlob, cancellationToken).ConfigureAwait(false);
        return new CngBcdApprovalResult(signed.Token, signed.KeyId, signed.Payload, _trustFilePath);
    }

    /// <inheritdoc />
    public async Task<string> EnsureAndStageTrustAnchorAsync(
        string stagingDirectory,
        nint parentWindowHandle,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var publicKeyBlob = await Task.Run(() => EnsureKeyAndGetPublicBlob(parentWindowHandle), cancellationToken)
            .ConfigureAwait(false);
        await EnsureTrustFileAndAclAsync(publicKeyBlob, cancellationToken).ConfigureAwait(false);
        return await StageTrustAnchorAsync(stagingDirectory, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string> StageTrustAnchorAsync(
        string stagingDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(_trustFilePath))
        {
            throw new BcdApprovalException("未找到本机 BCD 信任公钥（" + _trustFilePath + "）：请先通过 CNG 签发 BCD 授权信封。");
        }

        var anchor = BcdTrustAnchorStore.Load(_trustFilePath, out var loadError)
            ?? throw new BcdApprovalException(loadError ?? "本机 BCD 信任公钥无效。");
        var targetPath = BcdTrustAnchorStore.GetStagedTrustPath(
            stagingDirectory,
            _mode == BcdApprovalProtectionMode.Unattended);
        var targetDirectory = Path.GetDirectoryName(targetPath)!;

        await _trustGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(targetDirectory);
            var needWrite = true;
            if (File.Exists(targetPath))
            {
                var existing = await File.ReadAllBytesAsync(targetPath, cancellationToken).ConfigureAwait(false);
                needWrite = !existing.AsSpan().SequenceEqual(anchor.PublicKeyBlob);
            }

            if (needWrite)
            {
                var tempPath = targetPath + ".tmp-" + Guid.NewGuid().ToString("N");
                await File.WriteAllBytesAsync(tempPath, anchor.PublicKeyBlob, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, targetPath, overwrite: true);
            }

            await RestrictOrThrowAsync(targetDirectory, cancellationToken).ConfigureAwait(false);
            await RestrictOrThrowAsync(targetPath, cancellationToken).ConfigureAwait(false);
            return targetPath;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BcdApprovalException("写入暂存 BCD 信任公钥失败：" + exception.Message, exception);
        }
        finally
        {
            _trustGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trustGate.Dispose();
    }

    private byte[] EnsureKeyAndGetPublicBlob(nint parentWindowHandle)
    {
        try
        {
            using var key = OpenOrCreateKey(parentWindowHandle);
            using var ecdsa = new ECDsaCng(key);
            if (ecdsa.KeySize != 256)
            {
                throw new BcdApprovalException("CNG 密钥长度不是 P-256，拒绝使用。");
            }

            return ExportPublicBlob(key, ecdsa);
        }
        catch (BcdApprovalException)
        {
            throw;
        }
        catch (CryptographicException exception)
        {
            throw new BcdApprovalException(
                "创建或打开 CNG 保护密钥失败（可能用户取消或当前会话无法显示确认界面）：" + exception.Message,
                exception);
        }
    }

    private SignedPayload SignCore(CngBcdApprovalRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var key = OpenOrCreateKey(request.ParentWindowHandle);
            using var ecdsa = new ECDsaCng(key);
            if (ecdsa.KeySize != 256)
            {
                throw new BcdApprovalException("CNG 密钥长度不是 P-256，拒绝签发。");
            }

            var publicBlob = ExportPublicBlob(key, ecdsa);
            var keyId = BcdApprovalEnvelope.ComputeKeyId(publicBlob);
            var now = _clock().ToUniversalTime();
            var cap = SigningValidityCap;
            var validity = request.Validity ?? cap;
            if (validity <= TimeSpan.Zero || validity > cap)
            {
                throw new BcdApprovalException(
                    "BCD 授权有效期必须大于 0 且不超过 "
                    + cap.TotalMinutes.ToString(CultureInfo.InvariantCulture) + " 分钟（"
                    + (_mode == BcdApprovalProtectionMode.Unattended ? "无人值守机器密钥" : "人工密钥") + "）。");
            }

            var payload = BcdApprovalEnvelope.CreatePayload(request.Context, keyId, now, now.Add(validity));
            var token = BcdApprovalEnvelope.Sign(payload, ecdsa);
            return new SignedPayload(token, keyId, payload, publicBlob);
        }
        catch (BcdApprovalException)
        {
            throw;
        }
        catch (CryptographicException exception)
        {
            throw new BcdApprovalException(
                "CNG 签名失败（可能用户取消、当前会话无法显示确认界面或密钥受保护）：" + exception.Message,
                exception);
        }
        catch (ArgumentException exception)
        {
            throw new BcdApprovalException("BCD 授权请求参数非法：" + exception.Message, exception);
        }
    }

    private CngKey OpenOrCreateKey(nint parentWindowHandle)
    {
        var keyName = CngBcdApprovalKeyPolicy.GetKeyName(_mode);
        if (CngKey.Exists(keyName, KeyProvider, CngKeyOpenOptions.MachineKey))
        {
            var existing = CngKey.Open(keyName, KeyProvider, CngKeyOpenOptions.MachineKey);
            if (existing.Algorithm != CngAlgorithm.ECDsaP256)
            {
                existing.Dispose();
                throw new BcdApprovalException("已存在的 DesktopOps BCD 密钥不是 ECDSA P-256，拒绝使用。");
            }

            return existing;
        }

        return CngKey.Create(
            CngAlgorithm.ECDsaP256,
            keyName,
            _mode == BcdApprovalProtectionMode.Unattended
                ? CngBcdApprovalKeyPolicy.CreateUnattendedParameters()
                : CngBcdApprovalKeyPolicy.CreateParameters(parentWindowHandle));
    }

    private static byte[] ExportPublicBlob(CngKey key, ECDsaCng ecdsa)
    {
        try
        {
            var blob = key.Export(CngKeyBlobFormat.EccPublicBlob);
            if (blob.Length == BcdApprovalEnvelope.PublicKeyBlobLength)
            {
                return blob;
            }
        }
        catch (CryptographicException)
        {
            // ExportPolicy=None 下个别 KSP 可能拒绝 Export(EccPublicBlob)，回退由公开参数构造标准 CNG 公钥 blob；绝不导出私钥。
        }

        return BcdTrustAnchorStore.BuildPublicKeyBlobFromParameters(ecdsa.ExportParameters(includePrivateParameters: false));
    }

    private async Task EnsureTrustFileAndAclAsync(byte[] publicKeyBlob, CancellationToken cancellationToken)
    {
        await _trustGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_trustDirectory);
            if (File.Exists(_trustFilePath))
            {
                var existing = await File.ReadAllBytesAsync(_trustFilePath, cancellationToken).ConfigureAwait(false);
                if (!existing.AsSpan().SequenceEqual(publicKeyBlob))
                {
                    throw new BcdApprovalException(
                        "本机 BCD 信任公钥与当前 CNG 密钥不一致：" + _trustFilePath + "；拒绝继续（请人工核查密钥与信任锚）。");
                }
            }
            else
            {
                var tempPath = _trustFilePath + ".tmp-" + Guid.NewGuid().ToString("N");
                await File.WriteAllBytesAsync(tempPath, publicKeyBlob, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, _trustFilePath, overwrite: true);
            }

            await RestrictOrThrowAsync(_trustDirectory, cancellationToken).ConfigureAwait(false);
            await RestrictOrThrowAsync(_trustFilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BcdApprovalException("写入本机 BCD 信任公钥失败：" + exception.Message, exception);
        }
        finally
        {
            _trustGate.Release();
        }
    }

    private async Task RestrictOrThrowAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await FilePermissionLocker.RestrictPathToAdministratorsOrThrowAsync(_runner, path, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (FilePermissionLockException exception)
        {
            throw new BcdApprovalException("收紧 BCD 信任锚 ACL 失败（fail-closed）：" + exception.Message, exception);
        }
    }

    private sealed record SignedPayload(string Token, string KeyId, BcdApprovalPayload Payload, byte[] PublicKeyBlob);
}
