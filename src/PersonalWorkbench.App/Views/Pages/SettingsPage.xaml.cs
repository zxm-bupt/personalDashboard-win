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
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel) return;
        DataContext = new SettingsViewModel(App.Current.Services);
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

    /// <summary>WPF 的 PasswordBox 不能直接绑定，手动把输入同步到视图模型。</summary>
    private void OnTokenChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is PasswordBox box)
        {
            vm.TokenInput = box.Password;
        }
    }
}
