using System.Text.Json;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Pomodoro;

public enum PomodoroPhase
{
    Focus,
    ShortBreak,
    LongBreak,
}

public sealed record PomodoroSettings(int FocusMinutes = 25, int ShortBreakMinutes = 5, int LongBreakMinutes = 15);

/// <summary>一个阶段自然走完（不是跳过或重置）时的信息，用来弹出提醒。</summary>
public sealed record PhaseCompleted(PomodoroPhase Finished, PomodoroPhase Next, int NextMinutes)
{
    /// <summary>提醒文案，应用内弹窗和系统通知共用，保证两边说法一致。</summary>
    public (string Title, string Body, string ActionLabel) Describe() => Finished == PomodoroPhase.Focus
        ? ("专注完成", $"辛苦了，接下来{PomodoroTimer.PhaseLabel(Next)} {NextMinutes} 分钟。", "开始休息")
        : ("休息结束", $"准备开始下一个番茄，专注 {NextMinutes} 分钟。", "开始专注");
}

public sealed record FocusCompleted(string? TaskId, string StartedAt, string EndedAt);

/// <summary>
/// 番茄钟状态机，对应 macOS 版 src/hooks/usePomodoro.ts。由界面定时（约 250ms）调用 Tick。
/// 结束时间按绝对时刻记录，所以计时器被系统暂停一会儿也不会走慢。
/// </summary>
public sealed class PomodoroTimer
{
    public const string FocusNote = "番茄钟";
    private const string SettingsKey = "pomodoro_settings";

    private readonly IClock _clock;
    private readonly Action<string, string?>? _saveSetting;
    private DateTimeOffset? _endAt;
    private DateTimeOffset? _focusStartedAt;
    private string? _focusTaskId;

    public PomodoroTimer(IClock clock, Func<string, string?>? loadSetting = null, Action<string, string?>? saveSetting = null)
    {
        _clock = clock;
        _saveSetting = saveSetting;
        Settings = LoadSettings(loadSetting?.Invoke(SettingsKey));
        Remaining = PhaseDuration(Phase);
    }

    public PomodoroSettings Settings { get; private set; }
    public PomodoroPhase Phase { get; private set; } = PomodoroPhase.Focus;
    /// <summary>剩余秒数。</summary>
    public int Remaining { get; private set; }
    public bool Running { get; private set; }
    public int CompletedSessions { get; private set; }
    /// <summary>开始专注时要关联的任务（专注进行中不能改）。</summary>
    public string? SelectedTaskId { get; set; }

    public int TotalSeconds => PhaseDuration(Phase);
    public bool IsPaused => !Running && Remaining < TotalSeconds && Remaining > 0;
    public bool FocusLocked => Phase == PomodoroPhase.Focus && _focusStartedAt is not null;
    /// <summary>主按钮和托盘共用的动作文字。</summary>
    public string ActionLabel => Running ? "暂停" : IsPaused ? "继续" : "开始";
    public double Progress => TotalSeconds > 0 ? Math.Clamp(1 - (double)Remaining / TotalSeconds, 0, 1) : 0;

    /// <summary>专注阶段自然完成，需要记一条专注记录。</summary>
    public event EventHandler<FocusCompleted>? FocusCompleted;
    /// <summary>任意阶段自然完成（跳过和重置不会触发）。</summary>
    public event EventHandler<PhaseCompleted>? PhaseCompleted;
    /// <summary>开始专注前，要先结束其他正在进行的专注计时。</summary>
    public event EventHandler? StartingFocus;
    public event EventHandler? StateChanged;

    public static string PhaseLabel(PomodoroPhase phase) => phase switch
    {
        PomodoroPhase.Focus => "专注",
        PomodoroPhase.ShortBreak => "短休息",
        _ => "长休息",
    };

    public static string PhaseToken(PomodoroPhase phase) => phase switch
    {
        PomodoroPhase.Focus => "focus",
        PomodoroPhase.ShortBreak => "shortBreak",
        _ => "longBreak",
    };

    public static PomodoroPhase? ParsePhaseToken(string? token) => token switch
    {
        "focus" => PomodoroPhase.Focus,
        "shortBreak" => PomodoroPhase.ShortBreak,
        "longBreak" => PomodoroPhase.LongBreak,
        _ => null,
    };

    private int PhaseDuration(PomodoroPhase phase, PomodoroSettings? settings = null)
    {
        var s = settings ?? Settings;
        return phase switch
        {
            PomodoroPhase.Focus => s.FocusMinutes * 60,
            PomodoroPhase.ShortBreak => s.ShortBreakMinutes * 60,
            _ => s.LongBreakMinutes * 60,
        };
    }

    private int SecondsUntil(DateTimeOffset endAt) =>
        Math.Max(0, (int)Math.Ceiling((endAt - _clock.UtcNow).TotalMilliseconds / 1000.0));

    public void Tick()
    {
        if (!Running || _endAt is not { } endAt) return;
        var next = SecondsUntil(endAt);
        var changed = next != Remaining;
        Remaining = next;
        if (next <= 0)
        {
            CompletePhase();
            return;
        }
        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CompletePhase()
    {
        var now = _clock.UtcNow;
        var finished = Phase;
        PomodoroPhase nextPhase;

        if (Phase == PomodoroPhase.Focus)
        {
            var startedAt = _focusStartedAt ?? now.AddSeconds(-PhaseDuration(PomodoroPhase.Focus));
            FocusCompleted?.Invoke(this, new FocusCompleted(_focusTaskId, Iso.Format(startedAt), Iso.Format(now)));
            CompletedSessions += 1;
            nextPhase = CompletedSessions % 4 == 0 ? PomodoroPhase.LongBreak : PomodoroPhase.ShortBreak;
        }
        else
        {
            nextPhase = PomodoroPhase.Focus;
        }

        Phase = nextPhase;
        Remaining = PhaseDuration(nextPhase);
        Running = false;
        _endAt = null;
        _focusStartedAt = null;
        _focusTaskId = null;

        StateChanged?.Invoke(this, EventArgs.Empty);
        PhaseCompleted?.Invoke(this, new PhaseCompleted(finished, nextPhase, PhaseDuration(nextPhase) / 60));
    }

    /// <summary>开始 / 暂停 / 继续。</summary>
    public void Toggle()
    {
        if (Running)
        {
            Remaining = _endAt is { } endAt ? SecondsUntil(endAt) : Remaining;
            _endAt = null;
            Running = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var nextRemaining = Remaining <= 0 ? PhaseDuration(Phase) : Remaining;
        if (Phase == PomodoroPhase.Focus)
        {
            StartingFocus?.Invoke(this, EventArgs.Empty);
            if (_focusStartedAt is null)
            {
                _focusStartedAt = _clock.UtcNow;
                _focusTaskId = string.IsNullOrEmpty(SelectedTaskId) ? null : SelectedTaskId;
            }
        }

        Remaining = nextRemaining;
        _endAt = _clock.UtcNow.AddSeconds(nextRemaining);
        Running = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>只有番茄钟确实停在这个阶段时才开始；通知中心里的旧通知点了不会开错阶段，也不会把计时暂停。</summary>
    public bool StartIfStoppedAt(PomodoroPhase phase)
    {
        if (Phase != phase || Running) return false;
        Toggle();
        return true;
    }

    public void Reset()
    {
        Running = false;
        _endAt = null;
        _focusStartedAt = null;
        _focusTaskId = null;
        Remaining = PhaseDuration(Phase);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Skip()
    {
        Running = false;
        _endAt = null;
        _focusStartedAt = null;
        _focusTaskId = null;
        Phase = Phase == PomodoroPhase.Focus
            ? CompletedSessions % 4 == 3 ? PomodoroPhase.LongBreak : PomodoroPhase.ShortBreak
            : PomodoroPhase.Focus;
        Remaining = PhaseDuration(Phase);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateSettings(PomodoroSettings settings)
    {
        static int Clamp(int value) => Math.Clamp(value, 1, 180);
        var next = new PomodoroSettings(Clamp(settings.FocusMinutes), Clamp(settings.ShortBreakMinutes), Clamp(settings.LongBreakMinutes));
        if (next == Settings) return;
        Settings = next;
        _saveSetting?.Invoke(SettingsKey, JsonSerializer.Serialize(next));

        if (!Running)
        {
            Remaining = PhaseDuration(Phase);
            _endAt = null;
            _focusStartedAt = null;
            _focusTaskId = null;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static PomodoroSettings LoadSettings(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new PomodoroSettings();
        try
        {
            return JsonSerializer.Deserialize<PomodoroSettings>(json) ?? new PomodoroSettings();
        }
        catch (JsonException)
        {
            return new PomodoroSettings();
        }
    }
}
