using System.Windows;
using System.Windows.Controls;
using PersonalWorkbench.App.ViewModels;

namespace PersonalWorkbench.App.Views.Controls;

public partial class TaskCardView
{
    public TaskCardView() => InitializeComponent();

    private void OnToggleClick(object sender, RoutedEventArgs e) =>
        (DataContext as TaskCardViewModel)?.ToggleCommand.Execute(null);
}
