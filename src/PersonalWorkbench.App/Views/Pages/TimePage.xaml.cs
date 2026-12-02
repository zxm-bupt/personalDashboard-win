using System.Windows;
using System.Windows.Threading;
using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.App.Views.Pages;

public partial class TimePage
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public TimePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _clock.Tick += (_, _) => (DataContext as TimeViewModel)?.RefreshLive();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _clock.Start();
        if (DataContext is TimeViewModel) return;
        DataContext = new TimeViewModel(App.Current.Services, App.Current.Pomodoro, OpenCheckinDialog);
    }

    /// <summary>
    /// 离开页面（或隐藏到托盘时卸载页面）：退订视图模型的服务事件并断开绑定，
    /// 整页界面才能被回收。再次显示时 OnLoaded 会重新创建视图模型。
    /// </summary>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _clock.Stop();
        (DataContext as IDisposable)?.Dispose();
        DataContext = null;
    }

    private async void OpenCheckinDialog(Checkin? existing)
    {
        var draft = await DialogService.ShowCheckinAsync(existing);
        if (draft is null) return;

        var workbench = App.Current.Services.Workbench;
        if (existing is null)
        {
            workbench.AddCheckin(draft.ClockInAt, draft.ClockOutAt);
        }
        else
        {
            workbench.UpdateCheckin(existing.Id, draft.ClockInAt, draft.ClockOutAt);
        }
    }
}
