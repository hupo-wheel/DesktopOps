namespace DesktopOps.Infrastructure.Images;

/// <summary>断点传输状态；只保存校验器和长度，不保存源地址或凭据。</summary>
internal sealed record IncomingTransferState(
    long? TotalBytes = null,
    string? ETag = null,
    string? LastModified = null,
    long? SourceLength = null,
    long? SourceLastWriteUtcTicks = null);
