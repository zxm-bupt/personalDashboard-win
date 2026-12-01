using System.Windows;
using PersonalWorkbench.App.ViewModels;
using Wpf.Ui.Controls;

namespace PersonalWorkbench.App.Views.Pages;

public partial class SettingsPage
{
    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel) return;
        DataContext = new SettingsViewModel(App.Current.Services);
    }

    /// <summary>WPF 的 PasswordBox 不能直接绑定，手动把输入同步到视图模型。</summary>
    private void OnTokenChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is PasswordBox box)
        {
            vm.TokenInput = box.Password;
        }
    }
}
