using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DesktopOps.App;

/// <summary>进入新系统后、后台优化尚未完成（或失败）时单独显示的等待窗口。</summary>
public sealed class PostLogonWaitWindow : Window
{
    private readonly AppServices _services;
    private readonly bool _failed;
    private readonly PostLogonStateStore _store;
    private readonly TextBlock _title;
    private readonly TextBlock _body;
    private readonly TextBlock _detail;
    private readonly ProgressRing _ring;
    private readonly DispatcherQueueTimer _timer;
    private bool _rebootRequested;

    /// <summary>创建等待/失败提示窗口。</summary>
    public PostLogonWaitWindow(AppServices services, bool failed)
    {
        _services = services;
        _failed = failed;
        _store = PostLogonStateStore.CreateDefault();
        Title = failed ? "DesktopOps 系统优化失败" : "DesktopOps 系统优化进行中";

        _title = new TextBlock
        {
            Text = Title,
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        _body = new TextBlock
        {
            Text = failed
                ? "系统优化执行失败，本次不会自动重启，也不会打开软件安装界面。"
                : "系统优化尚未执行完毕，请耐心等待。",
            FontSize = 16,
            TextWrapping = TextWrapping.Wrap
        };
        _detail = new TextBlock
        {
            Text = failed
                ? "请查看日志：C:\\ProgramData\\DesktopOps\\postlogon\\postlogon.log"
                : "完成后系统将自动重启；重启完成后才会自动打开软件安装界面。",
            FontSize = 14,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        };
        _ring = new ProgressRing
        {
            IsActive = !failed,
            IsIndeterminate = true,
            Width = 40,
            Height = 40,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        var panel = new StackPanel
        {
            Spacing = 16,
            Padding = new Thickness(32),
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(_ring);
        panel.Children.Add(_title);
        panel.Children.Add(_body);
        panel.Children.Add(_detail);
        Content = new Grid
        {
            MinWidth = 540,
            MinHeight = 320,
            Children = { panel }
        };
        AppWindow.Resize(new SizeInt32(620, 400));
        AppIconService.Apply(this);

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += OnTick;
        UpdateFromState();
        _timer.Start();
    }

    /// <summary>窗口关闭或开始自动重启前停止状态轮询。</summary>
    public void PrepareForClose() => _timer.Stop();

    private void OnTick(DispatcherQueueTimer sender, object args) => UpdateFromState();

    private void UpdateFromState()
    {
        var state = _store.TryRead(out _);
        if (_failed || (state is not null && string.Equals(state.Status, PostLogonConstants.StatusFailed, StringComparison.OrdinalIgnoreCase)))
        {
            _ring.IsActive = false;
            _title.Text = "DesktopOps 系统优化失败";
            _body.Text = "系统优化执行失败，本次不会自动重启，也不会打开软件安装界面。";
            var error = state?.Error ?? "未知错误";
            var step = state?.CurrentStep ?? string.Empty;
            _detail.Text = "步骤：" + step + "\n错误：" + error
                + "\n日志：C:\\ProgramData\\DesktopOps\\postlogon\\postlogon.log";
            return;
        }

        if (state is not null && PostLogonStateStore.IsCompletedAwaitingReboot(state))
        {
            _ring.IsActive = false;
            _title.Text = "系统优化已完成，即将自动重启";
            _body.Text = "系统优化已经执行完毕，正在自动重启，请稍候。";
            _detail.Text = "重启完成后将自动打开软件安装界面。";
            RequestRebootOnce();
            return;
        }

        if (state is not null)
        {
            var total = state.Steps.Count;
            var done = state.CompletedSteps.Count;
            _body.Text = total > 0
                ? $"系统优化尚未执行完毕（{done}/{total}），请耐心等待。"
                : "系统优化尚未执行完毕，请耐心等待。";
            _detail.Text = "当前步骤：" + (state.CurrentStep ?? "准备中")
                + "\n完成后系统将自动重启；重启完成后才会自动打开软件安装界面。";
        }
    }

    private void RequestRebootOnce()
    {
        if (_rebootRequested)
        {
            return;
        }

        _rebootRequested = true;
        _ = RequestRebootAsync();
    }

    private async Task RequestRebootAsync()
    {
        _timer.Stop();
        try
        {
            await _services.ProcessRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "shutdown.exe",
                    Arguments = ["/r", "/t", "10", "/c", "DesktopOps optimization complete"],
                    Timeout = TimeSpan.FromSeconds(15)
                },
                CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _ = exception;
        }

        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _services.ShutdownAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            // 有界清理超时也会释放资源并让系统重启继续。
        }
    }
}
