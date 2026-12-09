namespace DesktopOps.Integration.Tests;

/// <summary>证据用例作用域：绑定当前用例 Id 并在 cases.jsonl 记录结果。</summary>
public sealed class CaseScope : IDisposable
{
    private readonly VmFixture _fixture;
    private readonly string _caseId;
    private readonly string _title;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly IDisposable _recordingScope;
    private bool _completed;

    internal CaseScope(VmFixture fixture, RecordingRemoteExecutor executor, string caseId, string title)
    {
        ArgumentNullException.ThrowIfNull(executor);
        _fixture = fixture;
        _caseId = caseId;
        _title = title;
        _recordingScope = RecordingRemoteExecutor.BeginCase(caseId);
    }

    public async Task RunAsync(Func<Task> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            await body().ConfigureAwait(false);
            Record("Passed", null);
        }
#pragma warning disable CA1031 // 记录失败后原样重抛，保留断言信息
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Record("Failed", exception.Message);
            throw;
        }
        finally
        {
            _completed = true;
        }
    }

    public void Dispose()
    {
        _recordingScope.Dispose();
        if (!_completed)
        {
            Record("Aborted", "用例未正常完成（异常中止）。");
        }
    }

    private void Record(string status, string? message)
    {
        var finishedAt = DateTimeOffset.UtcNow;
        _fixture.AppendCase(new
        {
            caseId = _caseId,
            title = _title,
            status,
            message,
            startedAt = _startedAt,
            finishedAt,
            durationMs = (finishedAt - _startedAt).TotalMilliseconds
        });
    }
}
