using System.Windows;
using System.Windows.Threading;
using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.App.Views.Pages;

public partial class DashboardPage
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += (_, _) => _clock.Stop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is DashboardViewModel) return;
        DataContext = new DashboardViewModel(App.Current.Services, EditTask);
        _clock.Tick += (_, _) => (DataContext as DashboardViewModel)?.RefreshLive();
        _clock.Start();
    }

    private async void OnAddTaskClick(object sender, RoutedEventArgs e)
    {
        var input = await DialogService.ShowTaskAsync();
        if (input is not null)
        {
            App.Current.Services.Workbench.CreateTask(input);
        }
    }

    private async void EditTask(WorkTask task)
    {
        var input = await DialogService.ShowTaskAsync(task);
        if (input is not null)
        {
            App.Current.Services.Workbench.UpdateTask(task.Id, input);
        }
    }
}
