using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
using System.Windows.Media.Imaging;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.App.Views.Pages;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Pomodoro;
using PersonalWorkbench.Core.Time;
using Wpf.Ui.Controls;

namespace PersonalWorkbench.App.Views;

public partial class MainWindow
{
    private readonly AppServices _services;
    private readonly MainViewModel _viewModel;
    private readonly MenuItem _pomodoroItem = new();
    private readonly MenuItem _checkinItem = new();
    private bool _allowClose;
    private bool _navigated;
    private TrayKeeper? _trayKeeper;
    private MemoryTrimmer? _memoryTrimmer;

    public MainWindow(AppServices services, PomodoroViewModel pomodoro)
    {
        _services = services;
        InitializeComponent();

        _viewModel = new MainViewModel(services);
        DataContext = _viewModel;
        Pomodoro = pomodoro;

        BuildNavigation();
        SetupTray();
        Loaded += OnLoaded;
    }

    public PomodoroViewModel Pomodoro { get; }

    /// <summary>弹出 ContentDialog 用的宿主，页面和同步确认都通过它。</summary>
    public ContentDialogHost DialogHost => RootContentDialog;

    /// <summary>和 macOS 版同一个规则：窗口开着、没最小化、有焦点才算前台。</summary>
    public bool IsForeground => IsVisible && IsActive && WindowState != WindowState.Minimized;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 等模板应用完再导航，NavigationView 才能正常创建第一页
        if (_navigated) return;
        _navigated = true;
        // 托盘图标的兜底：确认真的加上了任务栏，失败重试；资源管理器重启后重新添加
        _trayKeeper = new TrayKeeper(this, TrayIcon);
        _trayKeeper.Start();
        // 隐藏到托盘 3 秒后卸载页面、回收内存；重新显示时重建
        _memoryTrimmer = new MemoryTrimmer(this, Nav);
        // WPF-UI 在自己的 Loaded 里会带动画切到当前侧栏状态，每次启动都能看到侧栏伸缩一下；
        // 这里不带动画再切一次，直接落到保存的宽度
        VisualStateManager.GoToState(Nav, Nav.IsPaneOpen ? "PaneOpen" : "PaneCompact", false);
        Nav.Navigate(typeof(DashboardPage));
    }

    /// <summary>侧栏展开 / 收起只是本机的界面偏好，存在 settings 表里，不参与同步。</summary>
    private const string PaneOpenSettingKey = "ui_nav_pane_open";

    private void BuildNavigation()
    {
        Nav.MenuItems.Add(NavItem("仪表盘", SymbolRegular.Home24, typeof(DashboardPage)));
        Nav.MenuItems.Add(NavItem("任务", SymbolRegular.TaskListSquareLtr24, typeof(TasksPage)));
        Nav.MenuItems.Add(NavItem("时间", SymbolRegular.Clock24, typeof(TimePage)));
        Nav.FooterMenuItems.Add(NavItem("设置", SymbolRegular.Settings24, typeof(SettingsPage)));

        Nav.IsPaneOpen = _services.Repository.GetSetting(PaneOpenSettingKey) != "0";
        UpdateNavTooltips();
        Nav.PaneOpened += (_, _) => OnPaneToggled(true);
        Nav.PaneClosed += (_, _) => OnPaneToggled(false);
    }

    private static NavigationViewItem NavItem(string label, SymbolRegular symbol, Type page) =>
        new(label, symbol, page) { Tag = label };

    private void OnPaneToggled(bool open)
    {
        _services.Repository.SetSetting(PaneOpenSettingKey, open ? "1" : "0");
        UpdateNavTooltips();
    }

    /// <summary>收起后只剩图标，悬停时用提示显示名字；展开时文字已经在，不再重复提示。</summary>
    private void UpdateNavTooltips()
    {
        foreach (var item in Nav.MenuItems.OfType<NavigationViewItem>().Concat(Nav.FooterMenuItems.OfType<NavigationViewItem>()))
        {
            item.ToolTip = Nav.IsPaneOpen ? null : item.Tag;
        }
    }

    private void SetupTray()
    {
        // ICO 用 BitmapFrame 读取（BitmapImage 不保证支持 ICO），取第一帧 16px，正好是托盘大小
        var icon = BitmapFrame.Create(
            new Uri("pack://application:,,,/Assets/icon.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        TrayIcon.Icon = icon;
        AppTitleBar.Icon = new ImageIcon { Source = icon };
        // 窗口自己的图标（任务栏按钮、Alt+Tab）。不设的话 Windows 用资源管理器缓存的 exe 图标，
        // 换了图标后可能还显示旧的。WPF 会从同一个 ICO 解码器里挑合适的尺寸。
        Icon = icon;

        var open = new MenuItem { Header = "打开个人工作台", FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => ShowFromTray();

        _pomodoroItem.Click += (_, _) => _services.Pomodoro.Toggle();
        _checkinItem.Click += (_, _) =>
        {
            var summary = Summaries.SummarizeCheckins(_services.Workbench.Live.Checkins, _services.Workbench.Clock);
            if (summary is CheckinSummary.Working) _services.Workbench.ClockOut();
            else _services.Workbench.ClockIn();
        };

        var quit = new MenuItem { Header = "退出" };
        quit.Click += (_, _) => App.Current.Quit();

        var menu = new ContextMenu();
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(_pomodoroItem);
        menu.Items.Add(_checkinItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(quit);
        menu.Opened += (_, _) => UpdateTrayMenu();
        TrayIcon.Menu = menu;
        UpdateTrayMenu();
    }

    /// <summary>菜单每次打开时刷新，因为倒计时和打卡状态一直在变。</summary>
    private void UpdateTrayMenu()
    {
        var timer = _services.Pomodoro;
        _pomodoroItem.Header = $"{timer.ActionLabel}{PomodoroTimer.PhaseLabel(timer.Phase)}（{Format.Clock(timer.Remaining)}）";

        var summary = Summaries.SummarizeCheckins(_services.Workbench.Live.Checkins, _services.Workbench.Clock);
        _checkinItem.Header = summary switch
        {
            CheckinSummary.Working working => $"下班打卡（已工作 {Format.Duration(working.WorkedSeconds)}）",
            _ => "上班打卡",
        };
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // 先把置顶打开再关掉，能可靠地把窗口带到最前面，又不会一直压着别的窗口
        Topmost = true;
        Topmost = false;
    }

    /// <summary>
    /// 番茄钟到点提醒。前台用应用内弹窗；后台调用方会改发系统通知。
    /// 弹窗上只有“开始下一阶段”和“稍后”，按钮文字和系统通知共用同一份文案。
    /// </summary>
    public void ShowPomodoroAlert(PhaseCompleted completed)
    {
        var (title, body, action) = completed.Describe();
        var dialog = new ContentDialog(RootContentDialog)
        {
            Title = title,
            Content = body,
            PrimaryButtonText = action,
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.Primary,
        };
        _ = ShowPomodoroAlertAsync(dialog, completed.Next);
    }

    private async Task ShowPomodoroAlertAsync(ContentDialog dialog, PomodoroPhase next)
    {
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            _services.Pomodoro.StartIfStoppedAt(next);
        }
    }

    public bool ShowConfirmDialog(string title, string message) =>
        MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    protected override void OnClosing(CancelEventArgs e)
    {
        // 关窗口只是隐藏：番茄钟和打卡计时都要继续跑
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>真正退出前调用，允许窗口关闭。</summary>
    public void AllowClose() => _allowClose = true;

    /// <summary>退出时移除托盘图标，避免留下一个点不动的图标。</summary>
    public void DisposeTray() => TrayIcon.Dispose();
}
