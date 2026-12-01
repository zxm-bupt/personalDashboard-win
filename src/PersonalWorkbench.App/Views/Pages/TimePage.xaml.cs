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
        Unloaded += (_, _) => _clock.Stop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimeViewModel) return;
        DataContext = new TimeViewModel(App.Current.Services, App.Current.Pomodoro, OpenCheckinDialog);
        _clock.Tick += (_, _) => (DataContext as TimeViewModel)?.RefreshLive();
        _clock.Start();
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
