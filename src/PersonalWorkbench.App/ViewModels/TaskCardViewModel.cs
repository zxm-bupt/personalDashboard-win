using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.ViewModels;

/// <summary>任务卡片里的一个资源链接。</summary>
public sealed class ResourceItemViewModel
{
    private readonly WorkTask _task;
    private readonly AppServices _services;

    public ResourceItemViewModel(WorkTask task, TaskResource resource, AppServices services)
    {
        _task = task;
        _services = services;
        Resource = resource;
        OpenCommand = new RelayCommand(() => _services.Launcher.Open(_task, Resource));
        RemoveCommand = new RelayCommand(
            () => _services.Workbench.RemoveResources(_task.Id, new HashSet<string> { Resource.Id }),
            () => !IsRemote);
    }

    public TaskResource Resource { get; }

    public string Title => Resource.Title;

    public string Glyph => Resource.Kind switch
    {
        ResourceKinds.File => "▤",
        ResourceKinds.App => "▣",
        _ => "↗",
    };

    public bool IsRemote => _services.Launcher.IsRemote(Resource);

    public string Tooltip => IsRemote
        ? $"{Resource.Target}\n（在另一台电脑上添加，本机打不开）"
        : Resource.Target;

    public IRelayCommand OpenCommand { get; }
    public IRelayCommand RemoveCommand { get; }
}

/// <summary>一张任务卡片。</summary>
public sealed class TaskCardViewModel : ObservableObject
{
    private readonly AppServices _services;

    public TaskCardViewModel(WorkTask task, AppServices services, Action<WorkTask> edit)
    {
        _services = services;
        Task = task;
        Resources = task.Resources.Select(r => new ResourceItemViewModel(task, r, services)).ToList();

        ToggleCommand = new RelayCommand(() => _services.Workbench.ToggleTaskDone(Task.Id));
        StartCommand = new RelayCommand(() => _services.Workbench.StartTask(Task.Id), () => Task.Status == TaskStatuses.Todo);
        EditCommand = new RelayCommand(() => edit(Task));
        OpenAllCommand = new RelayCommand(() => _services.Launcher.OpenAll(Task), () => Resources.Count > 0);
        DeleteCommand = new RelayCommand(() =>
        {
            if (System.Windows.MessageBox.Show(
                    $"删除任务「{Task.Title}」？\n\n删除会同步到其他设备。",
                    "删除任务", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning)
                == System.Windows.MessageBoxResult.Yes)
            {
                _services.Workbench.DeleteTask(Task.Id);
            }
        });
    }

    public WorkTask Task { get; }

    public IReadOnlyList<ResourceItemViewModel> Resources { get; }

    public IRelayCommand ToggleCommand { get; }
    public IRelayCommand StartCommand { get; }
    public IRelayCommand EditCommand { get; }
    public IRelayCommand DeleteCommand { get; }
    public IRelayCommand OpenAllCommand { get; }

    public string Title => Task.Title;

    public string Description => Task.Description;

    public bool HasDescription => Task.Description.Length > 0;

    public bool HasResources => Resources.Count > 0;

    public bool IsDone => Task.Status == TaskStatuses.Done;

    public bool IsDoing => Task.Status == TaskStatuses.Doing;

    public string StatusText => Format.StatusLabel(Task.Status);

    public string PriorityText => Format.PriorityLabel(Task.Priority);

    public string DueText => Format.DueLabel(Task.DueAt, IsDone, _services.Workbench.Clock);

    public bool IsOverdue => Summaries.IsOverdue(Task, _services.Workbench.Clock);

    public bool IsDueSoon =>
        !IsDone && Summaries.IsDueSoon(Task.DueAt, _services.Workbench.Clock, days: 2);
}
