using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.App.ViewModels;

public enum TaskFilter
{
    All,
    Todo,
    Doing,
    Done,
}

/// <summary>任务页：筛选、搜索、卡片列表。</summary>
public sealed class TasksViewModel : ObservableObject, IDisposable
{
    /// <summary>页面卸载时退订服务事件。不退订的话，服务会一直引用这个视图模型（连带整页界面），
    /// 每切换一次页面就泄漏一份，而且每次数据变化所有旧页面都会跟着刷新。</summary>
    private readonly Action _unsubscribe;

    public void Dispose() => _unsubscribe();

    public const string FilterAll = "全部";
    public const string FilterTodo = "待办";
    public const string FilterDoing = "进行中";
    public const string FilterDone = "已完成";

    private readonly AppServices _services;
    private readonly Action<WorkTask> _edit;
    private TaskFilter _filter = TaskFilter.All;
    private string _keyword = "";

    public TasksViewModel(AppServices services, Action<WorkTask> edit)
    {
        _services = services;
        _edit = edit;
        EventHandler onChanged = (_, _) => Refresh();
        services.Workbench.Changed += onChanged;
        _unsubscribe = () => services.Workbench.Changed -= onChanged;
        Refresh();
    }

    public ObservableCollection<TaskCardViewModel> Items { get; } = [];

    public string Keyword
    {
        get => _keyword;
        set
        {
            if (!SetProperty(ref _keyword, value ?? "")) return;
            Refresh();
        }
    }

    public string SummaryText { get; private set; } = "";

    public bool HasItems => Items.Count > 0;

    public string EmptyText => _keyword.Length > 0 ? "没有匹配的任务。" : _filter switch
    {
        TaskFilter.Todo => "没有待办任务。",
        TaskFilter.Doing => "没有进行中的任务。",
        TaskFilter.Done => "还没有完成的任务。",
        _ => "还没有任务，先新建一个吧。",
    };

    public bool IsAll => _filter == TaskFilter.All;
    public bool IsTodo => _filter == TaskFilter.Todo;
    public bool IsDoing => _filter == TaskFilter.Doing;
    public bool IsDone => _filter == TaskFilter.Done;

    /// <summary>给筛选下拉框用：全部 / 待办 / 进行中 / 已完成。</summary>
    public int FilterIndex
    {
        get => (int)_filter;
        set
        {
            if (value < 0 || value > (int)TaskFilter.Done) return;
            SetFilter((TaskFilter)value);
        }
    }

    public void SetFilter(TaskFilter filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        Refresh();
    }

    public void Refresh()
    {
        var live = _services.Workbench.Live.Tasks;
        var filtered = live.Where(task => _filter switch
        {
            TaskFilter.Todo => task.Status == TaskStatuses.Todo,
            TaskFilter.Doing => task.Status == TaskStatuses.Doing,
            TaskFilter.Done => task.Status == TaskStatuses.Done,
            _ => true,
        });

        var keyword = _keyword.Trim();
        if (keyword.Length > 0)
        {
            filtered = filtered.Where(task =>
                task.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || task.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || task.Resources.Any(r => r.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        }

        Items.Clear();
        foreach (var task in Summaries.SortTasks(filtered))
        {
            Items.Add(new TaskCardViewModel(task, _services, _edit));
        }

        var open = live.Count(t => t.Status != TaskStatuses.Done);
        SummaryText = $"共 {live.Count} 项 · 未完成 {open} 项";
        OnPropertyChanged(string.Empty);
    }
}
