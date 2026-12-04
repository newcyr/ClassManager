using System.Windows;
using System.Windows.Threading;

namespace ClassManager.App;

public enum AutoLoginPromptResult
{
    AutoLogin,
    AlreadyLoggedIn,
    Timeout
}

/// <summary>
/// 快照恢复前的静默倒计时提醒（无声音、屏幕居中、约占屏幕 1/5）。
/// 13 秒内无操作则视为“自动登录”。
/// </summary>
public partial class AutoLoginPromptWindow : Window
{
    private readonly TaskCompletionSource<AutoLoginPromptResult> _tcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _timer;
    private int _seconds = 13;
    private bool _finished;

    public AutoLoginPromptResult Result { get; private set; } = AutoLoginPromptResult.Timeout;

    public AutoLoginPromptWindow(string subject)
    {
        InitializeComponent();

        if (!string.IsNullOrWhiteSpace(subject))
            DetailText.Text = $"检测到希沃已登录。即将恢复快照并登录「{subject}」，是否先退出当前账号？";

        var area = SystemParameters.WorkArea;
        Width = Math.Max(440, Math.Min(640, area.Width * 0.36));
        Height = Math.Max(250, Math.Min(360, area.Height * 0.32));

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _seconds--;
            CountdownText.Text = $"{_seconds} 秒后将自动执行，可按下方按钮取消。";
            if (_seconds <= 0) Finish(AutoLoginPromptResult.Timeout);
        };
        _timer.Start();
        UpdateCountdown();
    }

    public Task<AutoLoginPromptResult> WaitAsync() => _tcs.Task;

    private void UpdateCountdown()
    {
        CountdownText.Text = $"{_seconds} 秒后将自动执行，可按下方按钮取消。";
    }

    private void BtnAutoLogin_Click(object sender, RoutedEventArgs e) => Finish(AutoLoginPromptResult.AutoLogin);

    private void BtnAlreadyLoggedIn_Click(object sender, RoutedEventArgs e) =>
        Finish(AutoLoginPromptResult.AlreadyLoggedIn);

    private void Finish(AutoLoginPromptResult result)
    {
        if (_finished) return;
        _finished = true;
        Result = result;
        _timer.Stop();
        _tcs.TrySetResult(result);
        try { Close(); } catch { }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_finished)
        {
            _finished = true;
            _timer.Stop();
            _tcs.TrySetResult(AutoLoginPromptResult.Timeout);
        }
        base.OnClosed(e);
    }
}
