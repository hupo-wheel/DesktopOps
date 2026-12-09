namespace DesktopOps.Core.Tests.Execution;

internal sealed class CollectingProgress<T> : IProgress<T>
{
    public List<T> Items { get; } = [];

    public void Report(T value) => Items.Add(value);
}
