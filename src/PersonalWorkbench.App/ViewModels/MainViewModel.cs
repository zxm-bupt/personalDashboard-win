using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.ViewModels;

/// <summary>主窗口的标题栏和状态栏：版本、日期、同步状态。</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly AppServices _services;

    public MainViewModel(AppServices services)
    {
        _services = services;
        services.Sync.StatusChanged += (_, _) => Refresh();
        services.Workbench.Changed += (_, _) => Refresh();
        RefreshCommand = new AsyncRelayCommand(() => _services.Sync.SyncNowAsync(manual: true));
        Refresh();
    }

    public IAsyncRelayCommand RefreshCommand { get; }

    public string VersionText { get; } = $"v{AppInfo.Version}";

    public string TodayText => Format.FullDate(_services.Workbench.Clock.UtcNow);

    public string SyncText => _services.Sync.Message ?? (_services.Sync.Configured ? "等待同步" : "未配置同步");

    public bool IsSyncing => _services.Sync.State == SyncState.Syncing;

    public bool HasSyncError => _services.Sync.State is SyncState.Error or SyncState.Paused;

    private void Refresh() => OnPropertyChanged(string.Empty);
}

public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetName().Version is { } version
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "0.0.0";
}
