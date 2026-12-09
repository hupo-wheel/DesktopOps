namespace DesktopOps.Core.Execution;

/// <summary>同步转发的进度实现，避免线程池排队导致步骤进度丢失。</summary>
internal sealed class DelegateProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
