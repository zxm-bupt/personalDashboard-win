using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.ViewModels;

/// <summary>历史打卡的一行。“未打下班卡”的记录不算时长，理由和 macOS 版一样：
/// 否则它会一直按“现在”累加，月度统计每天都会变大。</summary>
public sealed class CheckinRowViewModel
{
    public CheckinRowViewModel(Checkin checkin, AppServices services, bool overlapping, Action<Checkin> edit)
    {
        Checkin = checkin;
        IsOverlap = overlapping;
        EditCommand = new RelayCommand(() => edit(Checkin));
        DeleteCommand = new RelayCommand(() => services.Workbench.DeleteCheckin(Checkin.Id));
    }

    public Checkin Checkin { get; }

    public string DateText => Format.Date(Checkin.ClockInAt);

    public string RangeText => Checkin.ClockOutAt is null
        ? $"{Format.Time(Checkin.ClockInAt)} – 进行中"
        : $"{Format.Time(Checkin.ClockInAt)} – {Format.Time(Checkin.ClockOutAt)}";

    public string DurationText => Checkin.ClockOutAt is null
        ? "未打下班卡"
        : Format.Duration(Summaries.DurationSeconds(Checkin.ClockInAt, Checkin.ClockOutAt, SystemClock.Instance));

    public bool IsMakeup => Checkin.Note == "补卡";

    public bool IsOverlap { get; }

    public string OverlapText => "时间重叠";

    public IRelayCommand EditCommand { get; }
    public IRelayCommand DeleteCommand { get; }
}

public sealed class FocusEntryRowViewModel
{
    public FocusEntryRowViewModel(TimeEntry entry, string title, AppServices services)
    {
        Entry = entry;
        Title = title;
        DeleteCommand = new RelayCommand(() => services.Workbench.DeleteTimeEntry(Entry.Id));
    }

    public TimeEntry Entry { get; }

    public string Title { get; }

    public string RangeText => Entry.EndedAt is null
        ? $"{Format.Time(Entry.StartedAt)} – 进行中"
        : $"{Format.Time(Entry.StartedAt)} – {Format.Time(Entry.EndedAt)}";

    public string DurationText => Entry.EndedAt is null
        ? "计时中"
        : Format.Duration(Summaries.DurationSeconds(Entry.StartedAt, Entry.EndedAt, SystemClock.Instance));

    public IRelayCommand DeleteCommand { get; }
}

/// <summary>时间页：打卡状态、今日专注、打卡历史、本月统计。</summary>
public sealed class TimeViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Action<Checkin?> _openCheckinDialog;

    public TimeViewModel(AppServices services, PomodoroViewModel pomodoro, Action<Checkin?> openCheckinDialog)
    {
        _services = services;
        Pomodoro = pomodoro;
        _openCheckinDialog = openCheckinDialog;
        ClockCommand = new RelayCommand(() =>
        {
            if (IsWorking) _services.Workbench.ClockOut();
            else _services.Workbench.ClockIn();
        });
        AddCheckinCommand = new RelayCommand(() => _openCheckinDialog(null));
        services.Workbench.Changed += (_, _) => Refresh();
        Refresh();
    }

    private IClock Clock => _services.Workbench.Clock;

    public IRelayCommand ClockCommand { get; }
    public IRelayCommand AddCheckinCommand { get; }

    public PomodoroViewModel Pomodoro { get; }

    public string DateText => Format.FullDate(Clock.UtcNow);

    public string CheckinTitle { get; private set; } = "";
    public string CheckinDetail { get; private set; } = "";
    public string WorkedText { get; private set; } = "";
    public string ClockButtonText { get; private set; } = "";
    public bool IsWorking { get; private set; }
    public bool HasCheckinDetail => CheckinDetail.Length > 0;

    public string TodayFocusText { get; private set; } = "";
    public string MonthText { get; private set; } = "";
    public string HistoryEmptyText => "还没有打卡记录。";

    public ObservableCollection<FocusEntryRowViewModel> TodayFocus { get; } = [];
    public ObservableCollection<CheckinRowViewModel> History { get; } = [];

    public bool HasTodayFocus => TodayFocus.Count > 0;
    public bool HasHistory => History.Count > 0;

    /// <summary>每秒调用：只刷新正在累加的打卡时长，不重建列表。</summary>
    public void RefreshLive()
    {
        var summary = Summaries.SummarizeCheckins(_services.Workbench.Live.Checkins, Clock);
        if (summary is CheckinSummary.Working working)
        {
            WorkedText = Format.Duration(working.WorkedSeconds);
            OnPropertyChanged(nameof(WorkedText));
        }
    }

    public void Refresh()
    {
        var live = _services.Workbench.Live;
        var summary = Summaries.SummarizeCheckins(live.Checkins, Clock);
        switch (summary)
        {
            case CheckinSummary.Working working:
                IsWorking = true;
                CheckinTitle = "工作中";
                CheckinDetail = $"上班 {Format.Time(working.FirstClockInAt)}";
                WorkedText = Format.Duration(working.WorkedSeconds);
                ClockButtonText = "下班打卡";
                break;
            case CheckinSummary.Finished finished:
                IsWorking = false;
                CheckinTitle = "已下班";
                CheckinDetail = $"{Format.Time(finished.FirstClockInAt)} – {Format.Time(finished.LastClockOutAt)}";
                WorkedText = Format.Duration(finished.WorkedSeconds);
                ClockButtonText = "上班打卡";
                break;
            default:
                IsWorking = false;
                CheckinTitle = "今天还没开始打卡";
                CheckinDetail = "";
                WorkedText = "—";
                ClockButtonText = "上班打卡";
                break;
        }

        var taskTitles = live.Tasks.ToDictionary(t => t.Id, t => t.Title);
        var today = DateKeys.Today(Clock);
        TodayFocus.Clear();
        foreach (var entry in Summaries.SortTimeEntries(live.TimeEntries.Where(e =>
                     e.Type == TimeEntryTypes.Focus && DateKeys.Of(e.StartedAt) == today)))
        {
            var title = entry.TaskId is not null && taskTitles.TryGetValue(entry.TaskId, out var name)
                ? (name.Length > 0 ? name : "未命名任务")
                : "未关联任务";
            TodayFocus.Add(new FocusEntryRowViewModel(entry, title, _services));
        }

        TodayFocusText = Format.Duration(Summaries.FocusSecondsToday(live.TimeEntries, Clock));

        // 本月统计只算已经打了下班卡的记录（忘记下班的不能无限累加）
        var month = DateKeys.Today(Clock)[..7];
        var completed = Summaries.SummarizeCompleted(
            live.Checkins.Where(c => c.Date.StartsWith(month, StringComparison.Ordinal)), Clock);
        MonthText = completed.Days == 0
            ? "本月还没有完成的打卡"
            : $"本月 {completed.Days} 天 · {Format.Duration(completed.TotalSeconds)}";

        var overlapping = Summaries.FindOverlappingCheckinIds(live.Checkins);
        History.Clear();
        foreach (var checkin in live.Checkins.OrderByDescending(c => Iso.ToUnixMs(c.ClockInAt)).Take(60))
        {
            History.Add(new CheckinRowViewModel(checkin, _services, overlapping.Contains(checkin.Id), c => _openCheckinDialog(c)));
        }

        OnPropertyChanged(string.Empty);
    }
}
