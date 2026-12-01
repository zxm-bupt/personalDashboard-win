using Wpf.Ui.Appearance;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Toolkit.Uwp.Notifications;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.App.Views;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Pomodoro;
using PersonalWorkbench.Core.Storage;
using PersonalWorkbench.Core.Sync;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\PersonalWorkbench.SingleInstance";
    private const string ActivateEventName = @"Local\PersonalWorkbench.Activate";

    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private DispatcherTimer? _pomodoroTick;
    private bool _shuttingDown;

    public static new App Current => (App)Application.Current;

    public AppServices Services { get; private set; } = null!;

    public PomodoroViewModel Pomodoro { get; private set; } = null!;

    public MainWindow Shell => (MainWindow)this.MainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        CrashReporter.Install(this);
        try
        {
            StartUp(e);
        }
        catch (Exception error)
        {
            // 启动阶段的异常不会到 DispatcherUnhandledException，这里兜住，否则进程静默退出
            CrashReporter.Report("启动", error);
            Shutdown(1);
        }
    }

    private void StartUp(StartupEventArgs e)
    {
        // 第二次启动时不再开一个新窗口，而是把已经在跑的那个叫到前台
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            try
            {
                EventWaitHandle.OpenExisting(ActivateEventName).Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // 第一个实例还没建好事件，忽略即可
            }
            Shutdown();
            return;
        }

        base.OnStartup(e);

        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PersonalWorkbench");
        Directory.CreateDirectory(dataDirectory);
        Services = BuildServices(dataDirectory);
        AppServices.Initialize(Services);

        Pomodoro = new PomodoroViewModel(Services);

        var window = new MainWindow(Services, Pomodoro);
        MainWindow = window;
        SystemThemeWatcher.Watch(window);

        _pomodoroTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _pomodoroTick.Tick += (_, _) => Services.Pomodoro.Tick();
        _pomodoroTick.Start();

        ListenForSecondInstance();
        ListenForToastActivation();

        // Windows 注销 / 关机时不再拦着窗口关闭
        SessionEnding += (_, _) => window.AllowClose();

        // 窗口回到前台时拉一次别的设备的改动；启动后立即同步一次并开始每分钟同步（和 macOS 版一致）
        window.Activated += (_, _) => Services.Sync.OnAppActivated();
        window.Show();
        Services.Sync.Start();
    }

    private AppServices BuildServices(string dataDirectory)
    {
        var repository = new SqliteRepository(Path.Combine(dataDirectory, "workbench.sqlite3"));
        var workbench = new WorkbenchService(repository);
        var pomodoro = new PomodoroTimer(SystemClock.Instance, repository.GetSetting, repository.SetSetting);

        // 专注阶段自然结束：记一条专注记录，关联的任务变为进行中
        pomodoro.FocusCompleted += (_, completed) =>
            workbench.AddFocusSession(completed.TaskId, completed.StartedAt, completed.EndedAt, PomodoroTimer.FocusNote);
        // 开始专注前先结束别的正在进行的计时（同时只有一段）
        pomodoro.StartingFocus += (_, _) => workbench.StopTimer();

        var syncSettings = new SyncSettings(repository, new DpapiTokenProtector());
        var sync = new SyncController(syncSettings, workbench, ConfirmMassDelete);

        pomodoro.PhaseCompleted += (_, completed) =>
        {
            // 在前台就弹应用内提醒，在后台发系统通知——和 macOS 版同一个规则
            if (Shell.IsForeground)
            {
                Shell.ShowPomodoroAlert(completed);
            }
            else
            {
                Services.Toasts.ShowPhaseComplete(completed);
            }
        };

        return new AppServices
        {
            Repository = repository,
            Workbench = workbench,
            Pomodoro = pomodoro,
            SyncSettings = syncSettings,
            Sync = sync,
            Toasts = new ToastService(),
            Launcher = new ResourceLauncher(workbench),
            DataDirectory = dataDirectory,
        };
    }

    private bool ConfirmMassDelete(int count) =>
        Dispatcher.Invoke(() => Shell.ShowConfirmDialog(
            "批量删除确认",
            $"这次同步会删除本机 {count} 条记录（是在另一台设备上删掉的）。\n\n" +
            "继续同步吗？选择“取消”会保留这些记录，并暂停自动同步。"));

    private void ListenForSecondInstance()
    {
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        var thread = new Thread(() =>
        {
            while (_activateEvent.WaitOne())
            {
                Dispatcher.BeginInvoke(() => Shell.ShowFromTray());
            }
        })
        {
            IsBackground = true,
            Name = "single-instance-listener",
        };
        thread.Start();
    }

    private void ListenForToastActivation()
    {
        ToastNotificationManagerCompat.OnActivated += arguments =>
        {
            ToastArguments args;
            try
            {
                args = ToastArguments.Parse(arguments.Argument);
            }
            catch (ArgumentException)
            {
                args = new ToastArguments();
            }

            Dispatcher.Invoke(() =>
            {
                var started = args.TryGetValue(ToastService.ArgumentAction, out var action)
                    && action == ToastService.ActionStartNext
                    && args.TryGetValue(ToastService.ArgumentPhase, out var phase)
                    && PomodoroTimer.ParsePhaseToken(phase) is { } next
                    // 通知中心里的旧通知可能已经过期：只有当番茄钟确实停在这个阶段时才开始
                    && Services.Pomodoro.StartIfStoppedAt(next);

                // 点按钮直接开始下一阶段，不抢走用户当前应用的焦点；点通知本体才打开窗口
                if (!started) Shell.ShowFromTray();
            });
        };
    }

    /// <summary>
    /// WPF-UI 的 DatePicker 模板把日历按钮的外边距写死为 0,6,4,6（共需 36 高），样式改不到。
    /// 输入框统一 32 高时按钮会被裁掉底部、图标偏下，这里在模板应用后改成 0,4,4,4。
    /// </summary>
    private void OnDatePickerLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.DatePicker picker
            && picker.Template?.FindName("PART_Button", picker) is FrameworkElement button)
        {
            button.Margin = new Thickness(0, 4, 4, 4);
        }
    }

    /// <summary>真正退出（托盘菜单里点“退出”）。关窗口只是隐藏，计时继续跑。</summary>
    public void Quit()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _pomodoroTick?.Stop();
        Shell.AllowClose();
        Shell.DisposeTray();
        Services.Sync.Dispose();
        Services.Repository.Dispose();
        _activateEvent?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex)
        {
            _instanceMutex?.ReleaseMutex();
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
