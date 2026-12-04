using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using ClassManager.Core;
using ClassManager.Seewo;

namespace ClassManager.App;

/// <summary>
/// 下课后静默监听：记录希沃界面的点击时间，在下一节课前 N 分钟按计划
/// 静默检查登录状态 → （已登录时）弹窗提醒 → 恢复快照 → 自动登录。
/// 不遮挡屏幕、不影响正常点击。
/// </summary>
public sealed class SeewoSnapshotScheduler
{
    private readonly App _app;
    private readonly DispatcherTimer _timer;
    private AppConfig _config;

    private IntPtr _hook;
    private LowLevelMouseProc? _hookProc;
    private DateTime _lastSeewoClick = DateTime.MinValue;
    private DateTime _monitorStart = DateTime.Now;

    private string _planKey = "";
    private bool _checked;
    private bool? _loggedIn;
    private bool _prompted;
    private AutoLoginPromptResult? _promptResult;
    private bool _busy;
    private bool _done;

    public SeewoSnapshotScheduler(App app, AppConfig config)
    {
        _app = app;
        _config = config;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => TickAsync();
    }

    private bool Enabled =>
        _config.AlarmEnabled &&
        _config.SeewoLoginEnabled &&
        _config.SnapshotRestoreEnabled &&
        _config.SeewoSnapshotEnabled &&
        SeewoSnapshotService.Exists(_config.SeewoSnapshotPath);

    public void Start() => _timer.Start();

    public void UpdateConfig(AppConfig config)
    {
        _config = config;
        if (!Enabled)
        {
            ResetPlan();
            StopMonitor();
        }
    }

    public void Stop()
    {
        _timer.Stop();
        StopMonitor();
    }

    private async void TickAsync()
    {
        if (_busy) return;

        try
        {
            if (!Enabled)
            {
                StopMonitor();
                ResetPlan();
                return;
            }

            var now = DateTime.Now;
            var next = ClassSessionEngine.GetNextSession(_config, now);
            if (next == null)
            {
                StopMonitor();
                return;
            }

            var plan = ClassSessionEngine.BuildPlan(_config, next);
            if (plan == null) return;

            if (!string.Equals(_planKey, next.Key, StringComparison.Ordinal))
            {
                ResetPlan();
                _planKey = next.Key;
                _monitorStart = now;
            }

            EnsureMonitor();

            if (_done) return;

            // 1) 恢复前 18 秒：静默检查希沃登录状态（不点击、不抢焦点）
            if (!_checked && now >= plan.CheckAt)
            {
                _checked = true;
                _busy = true;
                try
                {
                    _loggedIn = await new SeewoLoginService().CheckLoggedInSilentlyAsync();
                    AppPaths.Log("snapshot",
                        $"下一节「{next.Subject}」{next.Start:HH:mm}，静默检查登录状态：{(_loggedIn == true ? "已登录" : "未登录/未知")}");
                }
                finally { _busy = false; }
                return;
            }

            // 2) 恢复前 15 秒：已登录才弹窗（13 秒倒计时，无声音）
            if (_checked && _loggedIn == true && !_prompted && now >= plan.PromptAt && now < plan.RestoreAt)
            {
                _prompted = true;
                _busy = true;
                try
                {
                    var prompt = new AutoLoginPromptWindow(next.Subject);
                    prompt.Show();
                    _promptResult = await prompt.WaitAsync();
                    AppPaths.Log("snapshot", "用户选择：" + _promptResult);
                }
                catch (Exception ex)
                {
                    AppPaths.Log("snapshot", "弹窗提醒失败：" + ex.Message);
                    _promptResult = AutoLoginPromptResult.Timeout;
                }
                finally { _busy = false; }
                return;
            }

            // 3) 到点恢复快照并登录
            if (now >= plan.RestoreAt)
            {
                if (_promptResult == AutoLoginPromptResult.AlreadyLoggedIn)
                {
                    _done = true;
                    AppPaths.Log("snapshot", "用户选择保留当前登录，跳过本次快照恢复。");
                    return;
                }

                if (_app.IsAlarmShowing || IsRingWindow(now))
                {
                    _done = true;
                    AppPaths.Log("snapshot", "当前正在响铃/全屏提醒，跳过本次快照恢复。");
                    return;
                }

                if (!IsIdleEnough(now))
                {
                    _done = true;
                    AppPaths.Log("snapshot",
                        $"希沃在 {_config.SnapshotIdleMinutes} 分钟内仍有操作，跳过本次快照恢复。");
                    return;
                }

                _done = true;
                _busy = true;
                try
                {
                    var path = SeewoSnapshotService.ResolvePath(_config.SeewoSnapshotPath);
                    AppPaths.Log("snapshot", $"开始恢复快照：{path}");
                    var (ok, message) = await new SeewoSnapshotService().RestoreAsync(path);
                    AppPaths.Log("snapshot", message);
                    _app.NotifySnapshotStatus(message);

                    if (ok)
                    {
                        await Task.Delay(3000);
                        await LoginForSubjectAsync(next.Subject);
                    }
                }
                finally { _busy = false; }
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log("snapshot", "调度异常（已忽略）：" + ex.Message);
        }
    }

    private async Task LoginForSubjectAsync(string subject)
    {
        var account = _config.SeewoAccounts.FirstOrDefault(a =>
            string.Equals(a.Subject, subject, StringComparison.Ordinal) && a.HasPassword);
        if (account == null)
        {
            AppPaths.Log("seewo", $"科目「{subject}」未配置账号密码，快照恢复后未自动登录。");
            return;
        }
        await new SeewoLoginService().LoginAsync(account.Account, account.Password);
    }

    private bool IsIdleEnough(DateTime now)
    {
        var prev = ClassSessionEngine.GetPreviousSession(_config, now);
        var last = _lastSeewoClick;
        if (prev != null && prev.End > last) last = prev.End;
        if (_monitorStart > last) last = _monitorStart;
        return now - last >= TimeSpan.FromMinutes(Math.Max(0, _config.SnapshotIdleMinutes));
    }

    private bool IsRingWindow(DateTime now)
    {
        for (var d = -1; d <= 1; d++)
        {
            var day = now.Date.AddDays(d);
            foreach (var item in ScheduleEngine.GetTriggersForDate(_config, day))
            {
                if (Math.Abs((item.FireAt - now).TotalMinutes) <= 2) return true;
            }
        }
        return false;
    }

    private void ResetPlan()
    {
        _planKey = "";
        _checked = false;
        _loggedIn = null;
        _prompted = false;
        _promptResult = null;
        _done = false;
    }

    // ---------------- 低层鼠标钩子（只读点击位置，不拦截） ----------------

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private void EnsureMonitor()
    {
        if (_hook != IntPtr.Zero) return;
        _hookProc = HookCallback;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            AppPaths.Log("snapshot", "安装鼠标监听钩子失败，将仅按时间判断。");
    }

    private void StopMonitor()
    {
        if (_hook == IntPtr.Zero) return;
        try { UnhookWindowsHookEx(_hook); } catch { }
        _hook = IntPtr.Zero;
        _hookProc = null;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var message = wParam.ToInt32();
            if (message == WM_LBUTTONDOWN || message == WM_RBUTTONDOWN || message == WM_MBUTTONDOWN)
            {
                try
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var hwnd = WindowFromPoint(info.pt);
                    if (hwnd != IntPtr.Zero)
                    {
                        GetWindowThreadProcessId(hwnd, out var pid);
                        if (IsSeewoProcess(pid)) _lastSeewoClick = DateTime.Now;
                    }
                }
                catch
                {
                    // 钩子回调必须绝对安全，任何异常都不能影响鼠标
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool IsSeewoProcess(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var name = p.ProcessName;
            return name.StartsWith("EasiNote", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("Seewo", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
