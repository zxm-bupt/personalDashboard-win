using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PersonalWorkbench.App.Views;

namespace PersonalWorkbench.App.Services;

/// <summary>
/// 窗口隐藏到托盘后释放内存。窗口隐藏满 <see cref="Delay"/> 才动手（来回切换时不反复卸载 / 重建）：
/// <list type="number">
/// <item>卸载当前页面：页面的界面树、绑定、视图模型都可以被回收。</item>
/// <item>完整 GC 并压缩大对象堆，把空出来的托管堆还给系统。</item>
/// <item>清空进程工作集（SetProcessWorkingSetSize(-1, -1)），任务管理器里的“内存”随之下降；
///   之后用到的页会按需换回，不影响功能。</item>
/// </list>
/// 窗口再次显示时（托盘点击、通知、第二次启动，任何途径）重建刚才那一页。
/// 番茄钟、打卡计时、同步、托盘菜单都不在页面里，隐藏期间照常运行。
/// 每次的前后对比写进 logs/memory.log。
/// </summary>
public sealed class MemoryTrimmer
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(3);

    private readonly Window _window;
    private readonly AppNavigationView _nav;
    private readonly DispatcherTimer _timer;
    private readonly string _logPath = Path.Combine(CrashReporter.LogDirectory, "memory.log");

    public MemoryTrimmer(Window window, AppNavigationView nav)
    {
        _window = window;
        _nav = nav;
        _timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = Delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Trim();
        };
        _window.IsVisibleChanged += OnVisibleChanged;
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_window.IsVisible)
        {
            _timer.Stop();
            if (_nav.IsPageUnloaded)
            {
                _nav.ReloadPage();
                Log($"restore: {Snapshot()}");
            }
        }
        else
        {
            _timer.Start();
        }
    }

    private void Trim()
    {
        if (_window.IsVisible) return;
        var before = Snapshot();
        _nav.UnloadPage();
        // 等页面的 Unloaded 处理完（视图模型退订）再回收，否则它们还被引用着
        _window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (_window.IsVisible) return;
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            using (var process = Process.GetCurrentProcess())
            {
                SetProcessWorkingSetSize(process.Handle, -1, -1);
            }
            Log($"trim: before {before} -> after {Snapshot()}");
        });
    }

    private static string Snapshot()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return $"workingSet={process.WorkingSet64 / 1048576} MB, private={process.PrivateMemorySize64 / 1048576} MB, " +
               $"managed={GC.GetTotalMemory(false) / 1048576} MB";
    }

    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(CrashReporter.LogDirectory);
            File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 日志只是辅助观察，写不了不影响回收
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
