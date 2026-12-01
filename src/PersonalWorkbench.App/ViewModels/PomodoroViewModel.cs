using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Pomodoro;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.ViewModels;

public sealed record TaskOption(string? Id, string Title);

/// <summary>
/// 番茄钟界面的视图模型。计时状态机在 Core 的 PomodoroTimer 里，App 用 250ms 的定时器驱动它，
/// 这里只负责把状态转成文字和进度。
/// </summary>
public sealed class PomodoroViewModel : ObservableObject
{
    private readonly AppServices _services;
    private TaskOption _selectedTask;

    public PomodoroViewModel(AppServices services)
    {
        _services = services;
        _selectedTask = new TaskOption(null, "不关联任务");
        _services.Pomodoro.StateChanged += (_, _) => Refresh();
        _services.Workbench.Changed += (_, _) => RefreshTaskOptions();

        ToggleCommand = new RelayCommand(() => _services.Pomodoro.Toggle());
        ResetCommand = new RelayCommand(() => _services.Pomodoro.Reset());
        SkipCommand = new RelayCommand(() => _services.Pomodoro.Skip());

        RefreshTaskOptions();
        Refresh();
    }

    private PomodoroTimer Timer => _services.Pomodoro;

    public ObservableCollection<TaskOption> TaskOptions { get; } = [];

    public IRelayCommand ToggleCommand { get; }
    public IRelayCommand ResetCommand { get; }
    public IRelayCommand SkipCommand { get; }

    public string PhaseLabel => PomodoroTimer.PhaseLabel(Timer.Phase);

    public string RemainingText => Format.Clock(Timer.Remaining);

    /// <summary>0–100，给 ProgressBar 用。</summary>
    public double Progress => Timer.Progress * 100;

    public string ActionLabel => Timer.ActionLabel;

    public bool IsRunning => Timer.Running;

    public bool IsFocus => Timer.Phase == PomodoroPhase.Focus;

    public string PhaseHint => IsFocus ? "专心做一件事，计时结束会提醒你休息。" : "离开屏幕活动一下，回来继续下一个番茄。";

    public string SessionsText =>
        $"今天已完成 {Summaries.PomodorosToday(_services.Workbench.Live.TimeEntries, _services.Workbench.Clock)} 个番茄";

    public bool CanPickTask => !Timer.FocusLocked;

    public TaskOption SelectedTask
    {
        get => _selectedTask;
        set
        {
            if (value is null || !SetProperty(ref _selectedTask, value)) return;
            Timer.SelectedTaskId = value.Id;
        }
    }

    public void Refresh() => OnPropertyChanged(string.Empty);

    private void RefreshTaskOptions()
    {
        var keepId = _selectedTask.Id;
        TaskOptions.Clear();
        TaskOptions.Add(new TaskOption(null, "不关联任务"));
        foreach (var task in Summaries.SortTasks(_services.Workbench.Live.Tasks).Where(t => t.Status != TaskStatuses.Done))
        {
            var title = task.Title.Length > 0 ? task.Title : "未命名任务";
            TaskOptions.Add(new TaskOption(task.Id, title));
        }

        _selectedTask = TaskOptions.FirstOrDefault(o => o.Id == keepId) ?? TaskOptions[0];
        Timer.SelectedTaskId = _selectedTask.Id;
        OnPropertyChanged(nameof(TaskOptions));
        OnPropertyChanged(nameof(SelectedTask));
    }
}
