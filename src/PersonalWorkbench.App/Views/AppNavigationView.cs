using System.Windows;
using System.Windows.Navigation;
using Wpf.Ui.Controls;

namespace PersonalWorkbench.App.Views;

/// <summary>
/// WPF-UI 的 NavigationView，补上页面回收。原版有两处会让访问过的每一页一直留在内存里：
/// <list type="number">
/// <item>承载页面的 Frame 有自己的后退栈（journal）。按对象导航时，后退记录直接持有页面实例。
///   我们不用后退功能，每次导航完就清空。</item>
/// <item><c>PageToNavigationItemDictionary</c> 是普通 Dictionary，只增不删。只保留当前页那一条。</item>
/// </list>
/// 另外提供 <see cref="UnloadPage"/> / <see cref="ReloadPage"/>：隐藏到托盘时卸载当前页，
/// 重新显示时按同一类型新建一页（侧栏选中项不变）。
/// </summary>
public class AppNavigationView : NavigationView
{
    private Type? _unloadedPageType;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        NavigationViewContentPresenter.Navigated += OnFrameNavigated;
    }

    public bool IsPageUnloaded => _unloadedPageType is not null;

    /// <summary>移除当前页（页面触发 Unloaded，视图模型退订），记住它的类型。</summary>
    public void UnloadPage()
    {
        if (IsPageUnloaded || NavigationViewContentPresenter?.Content is not FrameworkElement page) return;
        _unloadedPageType = page.GetType();
        NavigationViewContentPresenter.Content = null;
        ReleaseHistory();
    }

    /// <summary>重新创建被卸载的那一页。页面构造函数无参（和 NavigationView 自己创建页面的方式一致）。</summary>
    public void ReloadPage()
    {
        if (_unloadedPageType is not { } type) return;
        _unloadedPageType = null;
        if (Activator.CreateInstance(type) is FrameworkElement page)
        {
            NavigationViewContentPresenter.Navigate(page);
        }
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e) => ReleaseHistory();

    private void ReleaseHistory()
    {
        var frame = NavigationViewContentPresenter;
        while (frame.CanGoBack) frame.RemoveBackEntry();

        var current = frame.Content as FrameworkElement;
        foreach (var stale in PageToNavigationItemDictionary.Keys.Where(page => !ReferenceEquals(page, current)).ToList())
        {
            PageToNavigationItemDictionary.Remove(stale);
        }
    }
}
