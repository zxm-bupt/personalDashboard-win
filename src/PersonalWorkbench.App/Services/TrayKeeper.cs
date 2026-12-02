using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Wpf.Ui.Tray.Controls;

namespace PersonalWorkbench.App.Services;

/// <summary>
/// 保证托盘图标真的在任务栏上。WPF-UI 4.3 的 NotifyIcon 有两个缺口：
/// <list type="number">
/// <item>只在控件第一次 OnRender 时注册一次，而且不看 Shell_NotifyIcon(ADD) 的返回值——
///   开机自启时资源管理器还没就绪、ADD 失败，它照样认为“已注册”，之后再也不会重试。</item>
/// <item>不处理 TaskbarCreated：资源管理器重启（系统更新、崩溃）后所有托盘图标被清空，它不会重新添加。</item>
/// </list>
/// 这里补上：启动后用 NIM_MODIFY 检查图标是否存在（不存在时 shell 返回失败），不在就重新注册，
/// 最多重试 5 次、间隔递增；收到 TaskbarCreated 时重新注册。每一步写进 logs/tray.log 方便排查。
/// </summary>
public sealed class TrayKeeper
{
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16)];

    private readonly Window _window;
    private readonly NotifyIcon _icon;
    private readonly string _logPath = Path.Combine(CrashReporter.LogDirectory, "tray.log");
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private int _attempt;

    public TrayKeeper(Window window, NotifyIcon icon)
    {
        _window = window;
        _icon = icon;
        TryResetLog();
    }

    /// <summary>窗口句柄创建后调用一次（SourceInitialized 之后）。</summary>
    public void Start()
    {
        var source = (HwndSource?)PresentationSource.FromVisual(_window);
        source?.AddHook(WndProc);
        Log($"start: window=0x{source?.Handle ?? 0:X}, taskbarCreated=0x{_taskbarCreated:X}");
        // 给 NotifyIcon 自己的 OnRender 注册留出时间，再检查
        Schedule(TimeSpan.FromMilliseconds(500));
    }

    private void Schedule(TimeSpan delay)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Check();
        };
        timer.Start();
    }

    private void Check()
    {
        if (IconExists())
        {
            Log($"ok: icon present (id={_icon.Id}, attempt={_attempt})");
            return;
        }
        if (_attempt >= RetryDelays.Length)
        {
            Log("gave up: icon still missing after retries");
            return;
        }
        Log($"missing: registered={_icon.IsRegistered}, id={_icon.Id}, re-registering (attempt {_attempt + 1})");
        Reregister();
        Schedule(RetryDelays[_attempt++]);
    }

    private void Reregister()
    {
        try
        {
            if (_icon.IsRegistered) _icon.Unregister();
            _icon.Register();
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or COMException)
        {
            Log($"register failed: {error.GetType().Name}: {error.Message}");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            // 资源管理器重启：图标都没了，重新添加并重新开始检查
            Log("TaskbarCreated: explorer restarted, re-registering");
            _attempt = 0;
            Reregister();
            Schedule(TimeSpan.FromSeconds(1));
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 对 WPF-UI 的托盘窗口（标题 wpfui_th_&lt;主窗口句柄&gt;_&lt;Id&gt;）发 NIM_MODIFY：图标存在才会成功，
    /// 收在溢出区（“^”）里的也算存在。只改提示文字，不改变图标外观。
    /// </summary>
    private bool IconExists()
    {
        if (!_icon.IsRegistered || _icon.Id <= 0) return false;
        var main = new WindowInteropHelper(_window).Handle;
        var title = $"wpfui_th_{main}_{_icon.Id}";
        var hook = FindWindow(null, title);
        if (hook == IntPtr.Zero) hook = FindWindowEx(main, IntPtr.Zero, null, title);
        if (hook == IntPtr.Zero)
        {
            Log($"check: tray window '{title}' not found");
            return false;
        }

        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = hook,
            uID = (uint)_icon.Id,
            uFlags = NifTip,
            szTip = _icon.TooltipText ?? "",
        };
        return Shell_NotifyIcon(NimModify, ref data);
    }

    private void TryResetLog()
    {
        try
        {
            Directory.CreateDirectory(CrashReporter.LogDirectory);
            File.WriteAllText(_logPath, "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 日志只是辅助排查，写不了不影响托盘
        }
    }

    private void Log(string message)
    {
        try
        {
            File.AppendAllText(_logPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private const uint NimModify = 0x1;
    private const uint NifTip = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
    private static extern IntPtr FindWindow(string? className, string windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowExW")]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string windowName);
}
