using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.App.Views.Dialogs;

public partial class TaskDialogContent
{
    public TaskDialogContent(WorkTask? task = null)
    {
        InitializeComponent();
        ViewModel = new TaskDialogViewModel(task);
        DataContext = ViewModel;
    }

    public TaskDialogViewModel ViewModel { get; }
}
