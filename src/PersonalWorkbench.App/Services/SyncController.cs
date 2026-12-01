using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Sync;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.Services;

public enum SyncState
{
    Idle,
    Syncing,
    Error,
    Paused,
}

/// <summary>
/// 自动同步的调度，和 macOS 版（useSync.ts）同样的四个时机：
/// 启动时一次、之后每 60 秒一次、窗口回到前台时一次、本地数据变化 5 秒后一次。
/// 前三个负责把别的设备的改动拉下来（比如在 Mac 上下班，Windows 一分钟内显示已下班）；
/// 最后一个负责尽快推送本机改动。失败只记录状态，下一个时机自动重试。
/// 批量删除被拒绝后暂停自动同步，直到用户手动同步一次。
/// </summary>
public sealed class SyncController : IDisposable
{
    private readonly SyncSettings _settings;
    private readonly WorkbenchService _workbench;
    private readonly Func<int, bool> _confirmRemovals;
    private static readonly TimeSpan ChangeDebounce = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);
    /// <summary>窗口频繁切换时不要每次都打服务器：距离上次同步不到这么久就跳过。</summary>
    private static readonly TimeSpan ActivationThrottle = TimeSpan.FromSeconds(10);

    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _poll;
    private DateTime _lastAttemptUtc = DateTime.MinValue;
    private WorkbenchState _seen;
    private bool _running;
    private bool _paused;

    public SyncController(SyncSettings settings, WorkbenchService workbench, Func<int, bool> confirmRemovals)
    {
        _settings = settings;
        _workbench = workbench;
        _confirmRemovals = confirmRemovals;
        _seen = workbench.State;

        _debounce = new DispatcherTimer { Interval = ChangeDebounce };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await SyncNowAsync(manual: false);
        };
        _poll = new DispatcherTimer { Interval = PollInterval };
        _poll.Tick += async (_, _) => await SyncNowAsync(manual: false);
        _workbench.Changed += OnWorkbenchChanged;
    }

    /// <summary>应用启动后调用：立即同步一次，并开始每 60 秒的定时同步。</summary>
    public void Start()
    {
        _poll.Start();
        _ = SyncNowAsync(manual: false);
    }

    /// <summary>窗口回到前台：拉一次别的设备的改动（10 秒内刚同步过就跳过）。</summary>
    public void OnAppActivated()
    {
        if (DateTime.UtcNow - _lastAttemptUtc < ActivationThrottle) return;
        _ = SyncNowAsync(manual: false);
    }

    public event EventHandler? StatusChanged;

    public SyncState State { get; private set; } = SyncState.Idle;

    public string? Message { get; private set; }

    public bool Configured => _settings.View().Configured;

    public bool IsPaused => _paused;

    public SyncConfigView Config => _settings.View();

    private void OnWorkbenchChanged(object? sender, EventArgs e)
    {
        // 只关心真正变化的记录列表；同步游标/时间戳的变化不该再触发一次同步（否则每 5 秒循环）
        var state = _workbench.State;
        var recordsChanged =
            !ReferenceEquals(state.Tasks, _seen.Tasks)
            || !ReferenceEquals(state.TimeEntries, _seen.TimeEntries)
            || !ReferenceEquals(state.Checkins, _seen.Checkins);
        _seen = state;

        if (!recordsChanged || !Configured) return;
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>手动同步总是执行；自动同步在未配置或被暂停时直接跳过。</summary>
    public async Task<SyncOutcome?> SyncNowAsync(bool manual)
    {
        if (!Configured)
        {
            if (manual || State != SyncState.Idle || Message != "未配置同步") SetStatus(SyncState.Idle, "未配置同步");
            return null;
        }
        if (_running) return null;
        if (_paused && !manual) return null;

        using var transport = _settings.CreateTransport();
        if (transport is null) return null;

        _running = true;
        _lastAttemptUtc = DateTime.UtcNow;
        SetStatus(SyncState.Syncing, "正在同步…");
        try
        {
            var engine = new SyncEngine(
                transport,
                () => _workbench.State,
                _workbench.Apply,
                count => Task.FromResult(_confirmRemovals(count)));
            var outcome = await engine.RunAsync();

            if (outcome is SyncOutcome.Paused paused)
            {
                _paused = true;
                SetStatus(SyncState.Paused, $"有 {paused.PendingRemovals} 条删除等待确认，自动同步已暂停");
            }
            else
            {
                _paused = false;
                var ok = (SyncOutcome.Ok)outcome;
                var at = _workbench.State.Sync.LastSyncAt;
                SetStatus(SyncState.Idle, at is null ? "已同步" : $"上次同步 {Format.Time(at)}");
            }
            return outcome;
        }
        catch (Exception error)
        {
            // 自动同步是 async void 定时器触发的，任何失败都要在这里收住，不能抛到 UI 线程外
            SetStatus(SyncState.Error, error.Message.Length == 0 ? "同步失败" : error.Message);
            return null;
        }
        finally
        {
            _running = false;
        }
    }

    /// <summary>保存配置。服务器地址变了就清空同步游标，从头同步（旧服务器上的历史不能带过来）。</summary>
    public SyncConfigView SaveConfig(string serverUrl, string? token, string? caPem)
    {
        var previousUrl = _settings.ServerUrl;
        var view = _settings.Save(serverUrl, token, caPem);
        if (SyncConfigRules.NormalizeServerUrl(serverUrl) != (previousUrl is null ? null : SyncConfigRules.NormalizeServerUrl(previousUrl)))
        {
            _workbench.Apply(state => state with { Sync = state.Sync with { Cursor = null, PushedUntil = null, ServerId = null, LastSyncAt = null } });
        }
        _paused = false;
        SetStatus(SyncState.Idle, "已保存，正在同步…");
        return view;
    }

    /// <summary>试一下能不能连上服务器；失败抛出带中文说明的异常。</summary>
    public async Task TestAsync()
    {
        using var transport = _settings.CreateTransport() ?? throw new SyncException("请先填写地址、令牌和 CA 证书");
        await transport.PingAsync();
    }

    private void SetStatus(SyncState state, string? message)
    {
        State = state;
        Message = message;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _debounce.Stop();
        _poll.Stop();
        _workbench.Changed -= OnWorkbenchChanged;
    }
}
