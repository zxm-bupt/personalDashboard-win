using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Microsoft.Win32;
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

/// <summary>年份 / 月份下拉框的一项；Value 为 null 表示“全部年份”或“全年”。</summary>
public sealed record PeriodOption(int? Value, string Label);

/// <summary>时间页：打卡状态、今日专注、打卡历史、本月统计、打卡导出。</summary>
public sealed class TimeViewModel : ObservableObject, IDisposable
{
    /// <summary>页面卸载时退订服务事件。不退订的话，服务会一直引用这个视图模型（连带整页界面），
    /// 每切换一次页面就泄漏一份，而且每次数据变化所有旧页面都会跟着刷新。</summary>
    private readonly Action _unsubscribe;

    public void Dispose() => _unsubscribe();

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
        ExportCommand = new RelayCommand(ExportCheckins);
        EventHandler onChanged = (_, _) => Refresh();
        services.Workbench.Changed += onChanged;
        _unsubscribe = () => services.Workbench.Changed -= onChanged;
        Refresh();
    }

    private IClock Clock => _services.Workbench.Clock;

    public IRelayCommand ClockCommand { get; }
    public IRelayCommand AddCheckinCommand { get; }
    public IRelayCommand ExportCommand { get; }

    /// <summary>年份：有记录的年份 + 今年（新的在前），最后是“全部年份”。</summary>
    public ObservableCollection<PeriodOption> YearOptions { get; } = [];

    /// <summary>月份：“全年” + 1–12 月。选了“全部年份”时禁用。</summary>
    public IReadOnlyList<PeriodOption> MonthOptions { get; } =
        [new PeriodOption(null, "全年"), .. Enumerable.Range(1, 12).Select(m => new PeriodOption(m, $"{m} 月"))];

    private PeriodOption? _selectedYear;
    private PeriodOption? _selectedMonth;

    /// <summary>打卡历史和导出的年份。默认今年。</summary>
    public PeriodOption? SelectedYear
    {
        get => _selectedYear;
        set
        {
            if (value is null || Equals(value, _selectedYear)) return;
            _selectedYear = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMonthEnabled));
            RefreshHistory();
        }
    }

    /// <summary>打卡历史和导出的月份。默认本月。</summary>
    public PeriodOption? SelectedMonth
    {
        get => _selectedMonth;
        set
        {
            if (value is null || Equals(value, _selectedMonth)) return;
            _selectedMonth = value;
            OnPropertyChanged();
            RefreshHistory();
        }
    }

    public bool IsMonthEnabled => SelectedYear?.Value is not null;

    /// <summary>当前选中的范围：null = 全部，"yyyy" 或 "yyyy-MM"。</summary>
    public string? Period => CheckinExport.Period(SelectedYear?.Value, IsMonthEnabled ? SelectedMonth?.Value : null);

    public string HistorySummaryText { get; private set; } = "";

    public string ExportMessage { get; private set; } = "";
    public bool HasExportMessage => ExportMessage.Length > 0;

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
    public string HistoryEmptyText { get; private set; } = "还没有打卡记录。";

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

        RefreshYearOptions(live.Checkins);
        RefreshHistory(notify: false);

        OnPropertyChanged(string.Empty);
    }

    /// <summary>按选中的年 / 月重建打卡历史。重叠标记仍然按全部记录判断（和导出一致）。</summary>
    private void RefreshHistory(bool notify = true)
    {
        var checkins = _services.Workbench.Live.Checkins;
        var period = Period;
        var selected = CheckinExport.Filter(checkins, period).OrderByDescending(c => Iso.ToUnixMs(c.ClockInAt)).ToList();
        var overlapping = Summaries.FindOverlappingCheckinIds(checkins);
        History.Clear();
        foreach (var checkin in selected)
        {
            History.Add(new CheckinRowViewModel(checkin, _services, overlapping.Contains(checkin.Id), c => _openCheckinDialog(c)));
        }

        var completed = Summaries.SummarizeCompleted(selected, Clock);
        var label = CheckinExport.PeriodLabel(period);
        HistorySummaryText = completed.Days == 0
            ? $"{label} 共 {selected.Count} 条"
            : $"{label} 共 {selected.Count} 条 · {completed.Days} 天 {Format.Duration(completed.TotalSeconds)}";
        HistoryEmptyText = checkins.Count == 0 ? "还没有打卡记录。" : $"{label}没有打卡记录。";

        if (!notify) return;
        OnPropertyChanged(nameof(Period));
        OnPropertyChanged(nameof(HistorySummaryText));
        OnPropertyChanged(nameof(HistoryEmptyText));
        OnPropertyChanged(nameof(HasHistory));
    }

    /// <summary>年份列表变了才重建，并保留用户已经选中的年份；第一次默认今年、本月。</summary>
    private void RefreshYearOptions(IReadOnlyCollection<Checkin> checkins)
    {
        var years = CheckinExport.Years(checkins, Clock);
        var wanted = years.Select(y => (int?)y).Append(null).ToList();
        if (!YearOptions.Select(o => o.Value).SequenceEqual(wanted))
        {
            var keep = _selectedYear;
            YearOptions.Clear();
            foreach (var year in years) YearOptions.Add(new PeriodOption(year, $"{year} 年"));
            YearOptions.Add(new PeriodOption(null, "全部年份"));
            // ComboBox 在列表重建时可能把 SelectedItem 清空，这里重新指向新列表里对应的那一项
            _selectedYear = YearOptions.FirstOrDefault(o => keep is not null && o.Value == keep.Value) ?? YearOptions[0];
        }

        if (_selectedMonth is null)
        {
            var month = int.Parse(DateKeys.Today(Clock)[5..7], System.Globalization.CultureInfo.InvariantCulture);
            _selectedMonth = MonthOptions.First(o => o.Value == month);
        }
    }

    private void ExportCheckins()
    {
        var period = Period;
        var dialog = new SaveFileDialog
        {
            Title = "导出打卡记录",
            FileName = CheckinExport.FileName(period),
            Filter = "CSV 表格 (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(System.Windows.Application.Current?.MainWindow) != true) return;

        try
        {
            // CSV 内容开头已经带了 BOM 字符，这里用不带 BOM 的编码写，避免写出两个 BOM
            var csv = CheckinExport.ToCsv(_services.Workbench.Live.Checkins, period);
            File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            ExportMessage = $"已导出{CheckinExport.PeriodLabel(period)}的打卡记录：{Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ExportMessage = $"导出失败：{error.Message}";
        }
        OnPropertyChanged(nameof(ExportMessage));
        OnPropertyChanged(nameof(HasExportMessage));
    }
}
