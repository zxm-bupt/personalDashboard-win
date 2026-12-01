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
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is TasksViewModel) return;
        DataContext = new TasksViewModel(App.Current.Services, EditTask);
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
