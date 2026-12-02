using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Pomodoro;
using PersonalWorkbench.Core.Sync;

namespace PersonalWorkbench.App.ViewModels;

/// <summary>设置页：番茄钟时长、多设备同步、数据管理。</summary>
public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    /// <summary>页面卸载时退订服务事件。不退订的话，服务会一直引用这个视图模型（连带整页界面），
    /// 每切换一次页面就泄漏一份，而且每次数据变化所有旧页面都会跟着刷新。</summary>
    private readonly Action _unsubscribe;

    public void Dispose() => _unsubscribe();

    private readonly AppServices _services;

    public SettingsViewModel(AppServices services)
    {
        _services = services;

        var settings = services.Pomodoro.Settings;
        FocusMinutesText = settings.FocusMinutes.ToString();
        ShortBreakMinutesText = settings.ShortBreakMinutes.ToString();
        LongBreakMinutesText = settings.LongBreakMinutes.ToString();

        var config = services.Sync.Config;
        ServerUrl = config.ServerUrl ?? "";
        HasToken = config.HasToken;

        SavePomodoroCommand = new RelayCommand(SavePomodoro);
        SaveSyncCommand = new AsyncRelayCommand(SaveSyncAsync);
        TestSyncCommand = new AsyncRelayCommand(TestSyncAsync);
        ClearSyncCommand = new RelayCommand(ClearSync);
        ClearAllCommand = new RelayCommand(ClearAll);
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);

        EventHandler onChanged = (_, _) => RefreshSyncStatus();
        services.Sync.StatusChanged += onChanged;
        _unsubscribe = () => services.Sync.StatusChanged -= onChanged;
        RefreshSyncStatus();
    }

    public string VersionText { get; } = $"v{AppInfo.Version}";

    public string DataPath => _services.DataDirectory;

    // ---- 番茄钟 ----

    public string FocusMinutesText { get; set; }
    public string ShortBreakMinutesText { get; set; }
    public string LongBreakMinutesText { get; set; }
    public string PomodoroMessage { get; private set; } = "";

    public IRelayCommand SavePomodoroCommand { get; }

    private void SavePomodoro()
    {
        if (!TryParseMinutes(FocusMinutesText, out var focus)
            || !TryParseMinutes(ShortBreakMinutesText, out var shortBreak)
            || !TryParseMinutes(LongBreakMinutesText, out var longBreak))
        {
            PomodoroMessage = "时长需要是 1–180 之间的整数（分钟）。";
            OnPropertyChanged(nameof(PomodoroMessage));
            return;
        }

        _services.Pomodoro.UpdateSettings(new PomodoroSettings(focus, shortBreak, longBreak));
        PomodoroMessage = "已保存。";
        OnPropertyChanged(nameof(PomodoroMessage));
    }

    private static bool TryParseMinutes(string text, out int value) =>
        int.TryParse(text.Trim(), out value) && value is >= 1 and <= 180;

    // ---- 同步 ----

    public string ServerUrl { get; set; }
    /// <summary>保存后清空；留空表示沿用已保存的令牌。</summary>
    public string TokenInput { get; set; } = "";
    /// <summary>留空表示沿用已保存的 CA 证书。</summary>
    public string CaInput { get; set; } = "";
    public bool HasToken { get; private set; }
    public string SyncStatusText { get; private set; } = "";
    public string SyncDetailText { get; private set; } = "";
    public string SyncMessage { get; private set; } = "";
    public string CaHint { get; private set; } = "";
    public string TokenHint => HasToken ? "已保存令牌，留空表示不修改" : "粘贴服务器部署时生成的令牌（至少 32 个字符）";

    public IAsyncRelayCommand SaveSyncCommand { get; }
    public IAsyncRelayCommand TestSyncCommand { get; }
    public IRelayCommand ClearSyncCommand { get; }

    private async Task SaveSyncAsync()
    {
        try
        {
            var view = _services.Sync.SaveConfig(
                ServerUrl,
                string.IsNullOrWhiteSpace(TokenInput) ? null : TokenInput,
                string.IsNullOrWhiteSpace(CaInput) ? null : CaInput);
            TokenInput = "";
            CaInput = "";
            HasToken = view.HasToken;
            CaHint = view.CaFingerprint is null ? "" : $"已保存 CA（指纹 {view.CaFingerprint}）";
            SyncMessage = "已保存，开始同步…";
            OnPropertyChanged(string.Empty);

            var outcome = await _services.Sync.SyncNowAsync(manual: true);
            SyncMessage = outcome is SyncOutcome.Ok ok
                ? $"同步完成：上传 {ok.Pushed} 条，下载 {ok.Pulled} 条。"
                : "已保存。";
        }
        catch (SyncException error)
        {
            SyncMessage = error.Message;
        }
        catch (Exception error)
        {
            SyncMessage = $"保存失败：{error.Message}";
        }
        OnPropertyChanged(nameof(SyncMessage));
    }

    private async Task TestSyncAsync()
    {
        try
        {
            await _services.Sync.TestAsync();
            SyncMessage = "连接正常，CA 证书和令牌都有效。";
        }
        catch (Exception error)
        {
            SyncMessage = $"连接失败：{error.Message}";
        }
        OnPropertyChanged(nameof(SyncMessage));
    }

    private void ClearSync()
    {
        if (MessageBox.Show(
                "清除同步配置？本机数据不会删除，只是不再同步。",
                "清除同步", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        _services.SyncSettings.Clear();
        _services.Workbench.Apply(state => state with
        {
            Sync = state.Sync with { Cursor = null, PushedUntil = null, ServerId = null, LastSyncAt = null },
        });
        ServerUrl = "";
        TokenInput = "";
        CaInput = "";
        HasToken = false;
        CaHint = "";
        SyncMessage = "已清除同步配置。";
        OnPropertyChanged(string.Empty);
    }

    private void RefreshSyncStatus()
    {
        SyncStatusText = _services.Sync.State switch
        {
            SyncState.Syncing => "正在同步",
            SyncState.Error => "同步失败",
            SyncState.Paused => "自动同步已暂停",
            _ => _services.Sync.Configured
                ? _services.Workbench.State.Sync.LastSyncAt is { } at ? $"上次同步 {Core.Time.Format.Time(at)}" : "等待首次同步"
                : "未配置",
        };
        SyncDetailText = _services.Sync.Message ?? "";
        if (_services.SyncSettings.CaPem is not null && CaHint.Length == 0)
        {
            var fingerprint = _services.SyncSettings.View().CaFingerprint;
            CaHint = fingerprint is null ? "" : $"已保存 CA（指纹 {fingerprint}）";
        }
        OnPropertyChanged(string.Empty);
    }

    // ---- 数据管理 ----

    public IRelayCommand ClearAllCommand { get; }
    public IRelayCommand OpenDataFolderCommand { get; }

    private void ClearAll()
    {
        if (MessageBox.Show(
                "清空任务、专注记录和打卡历史？\n\n删除会同步到其他设备（保留删除墓碑，避免下次同步又被带回来）。",
                "清空全部数据", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        // 清空期间不做任何拉取，否则另一台设备的数据会立刻补回来
        _services.Workbench.ClearAll();
        SyncMessage = "已清空本机数据。";
        OnPropertyChanged(nameof(SyncMessage));
    }

    private void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DataPath}\"") { UseShellExecute = true });
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "无法打开文件夹", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
