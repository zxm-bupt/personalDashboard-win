using System.Windows;
using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.App.Views.Pages;

public partial class TasksPage
{
    public TasksPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is TasksViewModel) return;
        DataContext = new TasksViewModel(App.Current.Services, EditTask);
    }

    /// <summary>
    /// 离开页面（或隐藏到托盘时卸载页面）：退订视图模型的服务事件并断开绑定，
    /// 整页界面才能被回收。再次显示时 OnLoaded 会重新创建视图模型。
    /// </summary>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        (DataContext as IDisposable)?.Dispose();
        DataContext = null;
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
