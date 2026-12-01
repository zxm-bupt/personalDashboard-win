using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.ViewModels;

/// <summary>编辑对话框里的一行资源。</summary>
public sealed class ResourceRowViewModel : ObservableObject
{
    private static readonly string[] Kinds = [ResourceKinds.Url, ResourceKinds.File, ResourceKinds.App];

    private int _kindIndex;
    private string _title;
    private string _target;

    public ResourceRowViewModel(TaskResource? existing = null)
    {
        Id = existing?.Id;
        _kindIndex = Math.Max(0, Array.IndexOf(Kinds, existing?.Kind ?? ResourceKinds.Url));
        _title = existing?.Title ?? "";
        _target = existing?.Target ?? "";
        PickCommand = new RelayCommand(Pick);
        RemoveCommand = new RelayCommand(() => RemoveRequested?.Invoke(this, EventArgs.Empty));
    }

    public string? Id { get; }

    public event EventHandler? RemoveRequested;

    public IRelayCommand PickCommand { get; }
    public IRelayCommand RemoveCommand { get; }

    public int KindIndex
    {
        get => _kindIndex;
        set
        {
            if (value < 0 || value >= Kinds.Length || !SetProperty(ref _kindIndex, value)) return;
            OnPropertyChanged(nameof(IsLink));
            OnPropertyChanged(nameof(CanPick));
            OnPropertyChanged(nameof(Placeholder));
        }
    }

    public string Kind => Kinds[KindIndex];

    public bool IsLink => Kind == ResourceKinds.Url;

    public bool CanPick => !IsLink;

    public string Placeholder => IsLink ? "https://…" : "点击右侧按钮选择文件或程序";

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value ?? "");
    }

    public string Target
    {
        get => _target;
        set => SetProperty(ref _target, value ?? "");
    }

    private void Pick()
    {
        var path = Kind == ResourceKinds.File
            ? ResourceLauncher.PickFile()
            : ResourceLauncher.PickApp();
        if (path is null) return;

        Target = path;
        if (Title.Trim().Length == 0)
        {
            Title = Path.GetFileNameWithoutExtension(path);
        }
    }

    public ResourceInput ToInput() => new(Id, Kind, Title.Trim(), Target.Trim());
}

/// <summary>新建 / 编辑任务的对话框。标题非空、DDL 时间能解析，才允许保存。</summary>
public sealed class TaskDialogViewModel : ObservableObject
{
    private static readonly string[] PrioritiesList =
        [Priorities.Urgent, Priorities.High, Priorities.Medium, Priorities.Low];

    public static IReadOnlyList<string> PriorityLabels { get; } = ["紧急", "高", "中", "低"];

    private readonly WorkTask? _editing;
    private string _title;
    private string _description;
    private DateTime? _dueDate;
    private string _dueTime;
    private int _priorityIndex;

    public TaskDialogViewModel(WorkTask? task = null)
    {
        _editing = task;
        _title = task?.Title ?? "";
        _description = task?.Description ?? "";
        _dueTime = "";

        if (task?.DueAt is { } due)
        {
            var local = TimeZoneInfo.ConvertTime(Iso.Parse(due), TimeZoneInfo.Local);
            _dueDate = local.LocalDateTime.Date;
            _dueTime = local.ToString("HH:mm");
        }

        var priority = task?.Priority ?? Priorities.Medium;
        _priorityIndex = Math.Max(0, Array.IndexOf(PrioritiesList, priority));

        AddResourceCommand = new RelayCommand(AddResource);
        foreach (var resource in task?.Resources ?? [])
        {
            Attach(new ResourceRowViewModel(resource));
        }
    }

    public IRelayCommand AddResourceCommand { get; }

    public ObservableCollection<ResourceRowViewModel> Resources { get; } = [];

    public bool IsEditing => _editing is not null;

    public string Title
    {
        get => _title;
        set
        {
            if (!SetProperty(ref _title, value ?? "")) return;
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(ErrorText));
        }
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value ?? "");
    }

    public DateTime? DueDate
    {
        get => _dueDate;
        set
        {
            if (!SetProperty(ref _dueDate, value)) return;
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(ErrorText));
        }
    }

    public string DueTime
    {
        get => _dueTime;
        set
        {
            if (!SetProperty(ref _dueTime, value ?? "")) return;
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(ErrorText));
        }
    }

    public int PriorityIndex
    {
        get => _priorityIndex;
        set => SetProperty(ref _priorityIndex, Math.Clamp(value, 0, PrioritiesList.Length - 1));
    }

    private string? BuildDueAt()
    {
        if (DueDate is not { } date) return null;
        // 只填日期不填时间时按 18:00 处理，和时间框里的占位提示一致
        var time = string.IsNullOrWhiteSpace(DueTime) ? "18:00" : DueTime.Trim();
        return DateKeys.Combine(date.ToString("yyyy-MM-dd"), time);
    }

    public bool IsValid => Title.Trim().Length > 0 && (DueDate is null || BuildDueAt() is not null);

    public string ErrorText => Title.Trim().Length == 0
        ? "请填写任务标题。"
        : DueDate is not null && BuildDueAt() is null
            ? "DDL 时间格式不正确，请用 HH:mm。"
            : "";

    public bool TryBuild(out TaskInput input)
    {
        input = default!;
        if (!IsValid) return false;

        var resources = Resources
            .Select(row => row.ToInput())
            .Where(row => row.Title.Length > 0 && row.Target.Length > 0)
            .ToList();

        input = new TaskInput(
            Title.Trim(),
            Description.Trim(),
            BuildDueAt(),
            PrioritiesList[PriorityIndex],
            resources);
        return true;
    }

    public void AddResource() => Attach(new ResourceRowViewModel());

    private void Attach(ResourceRowViewModel row)
    {
        row.RemoveRequested += (_, _) => Resources.Remove(row);
        Resources.Add(row);
    }
}
