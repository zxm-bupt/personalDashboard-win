using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.App.Views.Dialogs;

public partial class CheckinDialogContent
{
    public CheckinDialogContent(Checkin? existing = null)
    {
        InitializeComponent();
        ViewModel = new CheckinDialogViewModel(existing, Services.AppServices.Current);
        DataContext = ViewModel;
    }

    public CheckinDialogViewModel ViewModel { get; }
}
