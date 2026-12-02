using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.ViewModels;

/// <summary>仪表盘：今日概览、重点任务、即将到期、常用资源。</summary>
public sealed class DashboardViewModel : ObservableObject, IDisposable
{
    /// <summary>页面卸载时退订服务事件。不退订的话，服务会一直引用这个视图模型（连带整页界面），
    /// 每切换一次页面就泄漏一份，而且每次数据变化所有旧页面都会跟着刷新。</summary>
    private readonly Action _unsubscribe;

    public void Dispose() => _unsubscribe();

    private readonly AppServices _services;
    private readonly Action<WorkTask> _edit;

    public DashboardViewModel(AppServices services, Action<WorkTask> edit)
    {
        _services = services;
        _edit = edit;
        EventHandler onChanged = (_, _) => Refresh();
        services.Workbench.Changed += onChanged;
        _unsubscribe = () => services.Workbench.Changed -= onChanged;
        Refresh();
    }

    private IClock Clock => _services.Workbench.Clock;

    public string DateText => Format.FullDate(Clock.UtcNow);

    public string Greeting
    {
        get
        {
            var hour = TimeZoneInfo.ConvertTime(Clock.UtcNow, TimeZoneInfo.Local).Hour;
            return hour switch
            {
                < 6 => "夜深了，早点休息。",
                < 11 => "早上好，今天想先完成什么？",
                < 14 => "中午好，先看看待办。",
                < 19 => "下午好，保持节奏。",
                _ => "晚上好，收个尾。",
            };
        }
    }

    public string TodoTodayText { get; private set; } = "";
    public string OverdueText { get; private set; } = "";
    public string FocusText { get; private set; } = "";
    public string CheckinTitle { get; private set; } = "";
    public string CheckinDetail { get; private set; } = "";
    public string CheckinWorkedText { get; private set; } = "";

    public bool HasCheckinDetail => CheckinDetail.Length > 0;

    public ObservableCollection<TaskCardViewModel> TodayTasks { get; } = [];
    public ObservableCollection<TaskCardViewModel> DueSoonTasks { get; } = [];
    public ObservableCollection<ResourceItemViewModel> QuickResources { get; } = [];

    public bool HasTodayTasks => TodayTasks.Count > 0;
    public bool HasDueSoonTasks => DueSoonTasks.Count > 0;
    public bool HasQuickResources => QuickResources.Count > 0;

    public string TodayTasksEmptyText => "今天没有安排任务。";

    /// <summary>每秒调用：只刷新需要走动的文字，不重建卡片列表。</summary>
    public void RefreshLive()
    {
        var summary = Summaries.SummarizeCheckins(_services.Workbench.Live.Checkins, Clock);
        if (summary is CheckinSummary.Working working)
        {
            CheckinWorkedText = Format.Duration(working.WorkedSeconds);
            OnPropertyChanged(nameof(CheckinWorkedText));
        }
    }

    public void Refresh()
    {
        var live = _services.Workbench.Live;
        var tasks = live.Tasks;

        TodoTodayText = $"{tasks.Count(t => t.Status != TaskStatuses.Done && Summaries.IsToday(t.DueAt, Clock))} 项";
        OverdueText = $"{tasks.Count(t => Summaries.IsOverdue(t, Clock))} 项";
        FocusText = Format.Duration(Summaries.FocusSecondsToday(live.TimeEntries, Clock));

        var summary = Summaries.SummarizeCheckins(live.Checkins, Clock);
        switch (summary)
        {
            case CheckinSummary.Working working:
                CheckinTitle = "工作中";
                CheckinDetail = $"上班 {Format.Time(working.FirstClockInAt)}";
                CheckinWorkedText = Format.Duration(working.WorkedSeconds);
                break;
            case CheckinSummary.Finished finished:
                CheckinTitle = "已下班";
                CheckinDetail = $"{Format.Time(finished.FirstClockInAt)} – {Format.Time(finished.LastClockOutAt)}";
                CheckinWorkedText = Format.Duration(finished.WorkedSeconds);
                break;
            default:
                CheckinTitle = "今天还没开始打卡";
                CheckinDetail = "";
                CheckinWorkedText = "—";
                break;
        }

        var dueToday = Summaries.SortTasks(tasks.Where(t =>
            t.Status != TaskStatuses.Done
            && (Summaries.IsToday(t.DueAt, Clock) || t.Status == TaskStatuses.Doing))).Take(6).ToList();

        TodayTasks.Clear();
        foreach (var task in dueToday) TodayTasks.Add(new TaskCardViewModel(task, _services, _edit));

        var todayIds = dueToday.Select(t => t.Id).ToHashSet();
        DueSoonTasks.Clear();
        foreach (var task in Summaries.SortTasks(tasks.Where(t =>
                     t.Status != TaskStatuses.Done
                     && !todayIds.Contains(t.Id)
                     && Summaries.IsDueSoon(t.DueAt, Clock, days: 7))).Take(5))
        {
            DueSoonTasks.Add(new TaskCardViewModel(task, _services, _edit));
        }

        QuickResources.Clear();
        foreach (var resource in tasks
                     .Where(t => t.Status != TaskStatuses.Done)
                     .SelectMany(t => t.Resources.Select(r => (Task: t, Resource: r)))
                     .GroupBy(pair => pair.Resource.Id)
                     .Select(group => group.First())
                     .Take(8))
        {
            QuickResources.Add(new ResourceItemViewModel(resource.Task, resource.Resource, _services));
        }

        OnPropertyChanged(string.Empty);
    }
}
