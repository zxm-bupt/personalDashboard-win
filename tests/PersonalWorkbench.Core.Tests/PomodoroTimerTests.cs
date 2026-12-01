using PersonalWorkbench.Core.Pomodoro;

namespace PersonalWorkbench.Core.Tests;

public class PomodoroTimerTests
{
    private readonly FakeClock _clock = new();
    private readonly PomodoroTimer _timer;
    private readonly List<PhaseCompleted> _phases = [];
    private readonly List<FocusCompleted> _focus = [];

    public PomodoroTimerTests()
    {
        _timer = new PomodoroTimer(_clock);
        _timer.PhaseCompleted += (_, e) => _phases.Add(e);
        _timer.FocusCompleted += (_, e) => _focus.Add(e);
    }

    private void Run(double seconds)
    {
        for (var s = 0.0; s < seconds; s += 0.25)
        {
            _clock.AdvanceSeconds(0.25);
            _timer.Tick();
        }
    }

    [Fact]
    public void Focus_runs_out_records_a_session_and_moves_to_a_short_break()
    {
        _timer.SelectedTaskId = "t1";
        _timer.Toggle();
        Run(25 * 60);

        var focus = Assert.Single(_focus);
        Assert.Equal("t1", focus.TaskId);
        Assert.Equal("2026-11-01T01:00:00.000Z", focus.StartedAt);
        var phase = Assert.Single(_phases);
        Assert.Equal(new PhaseCompleted(PomodoroPhase.Focus, PomodoroPhase.ShortBreak, 5), phase);
        Assert.Equal(("专注完成", "辛苦了，接下来短休息 5 分钟。", "开始休息"), phase.Describe());
        Assert.Equal(PomodoroPhase.ShortBreak, _timer.Phase);
        Assert.False(_timer.Running);
    }

    [Fact]
    public void Every_fourth_focus_is_followed_by_a_long_break()
    {
        for (var i = 0; i < 4; i++)
        {
            _timer.Toggle();
            Run(_timer.TotalSeconds);
            if (i < 3)
            {
                _timer.Toggle();
                Run(_timer.TotalSeconds);
            }
        }
        Assert.Equal(PomodoroPhase.LongBreak, _timer.Phase);
        Assert.Equal(4, _focus.Count);
    }

    [Fact]
    public void Pausing_keeps_the_remaining_time_and_resuming_continues_from_it()
    {
        _timer.Toggle();
        Run(60);
        _timer.Toggle();
        Assert.True(_timer.IsPaused);
        Assert.Equal("继续", _timer.ActionLabel);

        _clock.AdvanceSeconds(3600); // 暂停期间时间照常流逝
        _timer.Tick();
        Assert.Equal(24 * 60, _timer.Remaining);

        _timer.Toggle();
        Assert.Equal("暂停", _timer.ActionLabel);
        Run(24 * 60);
        Assert.Single(_phases);
    }

    [Fact]
    public void Skip_and_reset_never_raise_a_completion()
    {
        _timer.Toggle();
        Run(10);
        _timer.Skip();
        _timer.Toggle();
        _timer.Reset();
        Assert.Empty(_phases);
        Assert.Empty(_focus);
    }

    [Fact]
    public void A_stale_notification_button_cannot_start_the_wrong_phase_or_pause_a_running_one()
    {
        Assert.False(_timer.StartIfStoppedAt(PomodoroPhase.ShortBreak));
        Assert.True(_timer.StartIfStoppedAt(PomodoroPhase.Focus));
        Assert.False(_timer.StartIfStoppedAt(PomodoroPhase.Focus));
        Assert.True(_timer.Running);
    }

    [Fact]
    public void Settings_are_clamped_saved_and_reloaded()
    {
        var store = new Dictionary<string, string?>();
        var timer = new PomodoroTimer(_clock, k => store.GetValueOrDefault(k), (k, v) => store[k] = v);
        timer.UpdateSettings(new PomodoroSettings(0, 300, 10));
        Assert.Equal(new PomodoroSettings(1, 180, 10), timer.Settings);

        var reloaded = new PomodoroTimer(_clock, k => store.GetValueOrDefault(k));
        Assert.Equal(timer.Settings, reloaded.Settings);
        Assert.Equal(60, reloaded.Remaining);
    }
}
