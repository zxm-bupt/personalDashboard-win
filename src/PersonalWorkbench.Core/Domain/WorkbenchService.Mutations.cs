using System.Collections.Immutable;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Domain;

// 所有修改操作。规则：删除只打墓碑；修改通过 RecordOps.UpdateLive 自动盖修改时间。
public sealed partial class WorkbenchService
{
    public WorkTask CreateTask(TaskInput input)
    {
        var now = Now();
        var task = new WorkTask
        {
            Id = _newId(),
            Title = input.Title.Trim(),
            Description = input.Description.Trim(),
            DueAt = input.DueAt,
            Priority = input.Priority,
            Status = TaskStatuses.Todo,
            Resources = NormalizeResources(input.Resources),
            CreatedAt = now,
            UpdatedAt = now,
        };
        Apply(s => s with { Tasks = s.Tasks.Insert(0, task) });
        return task;
    }

    public void UpdateTask(string id, TaskInput input) => Apply(s => s with
    {
        Tasks = RecordOps.UpdateLive(s.Tasks, Now(), task => task.Id != id ? task : task with
        {
            Title = input.Title.Trim(),
            Description = input.Description.Trim(),
            DueAt = input.DueAt,
            Priority = input.Priority,
            Resources = NormalizeResources(input.Resources, task.Resources),
        }),
    });

    public void DeleteTask(string id)
    {
        var now = Now();
        Apply(s => s with
        {
            Tasks = RecordOps.Tombstone(s.Tasks, now, t => t.Id == id),
            TimeEntries = RecordOps.DetachTimeEntries(s.TimeEntries, new HashSet<string> { id }, now),
        });
    }

    public void ToggleTaskDone(string id)
    {
        var now = Now();
        Apply(s =>
        {
            var isDone = s.Tasks.FirstOrDefault(t => t.Id == id)?.Status == TaskStatuses.Done;
            return s with
            {
                Tasks = RecordOps.UpdateLive(s.Tasks, now, t => t.Id != id ? t : t with
                {
                    Status = isDone ? TaskStatuses.Todo : TaskStatuses.Done,
                    CompletedAt = isDone ? null : now,
                }),
                // 完成任务时结束正在进行的专注计时
                TimeEntries = isDone ? s.TimeEntries : RecordOps.EndOpenFocus(s.TimeEntries, now),
            };
        });
    }

    public void StartTask(string id) => Apply(s => s with
    {
        Tasks = RecordOps.UpdateLive(s.Tasks, Now(), t =>
            t.Id == id && t.Status == TaskStatuses.Todo ? t with { Status = TaskStatuses.Doing } : t),
    });

    public void StopTimer() => Apply(s => s with { TimeEntries = RecordOps.EndOpenFocus(s.TimeEntries, Now()) });

    public void ClockIn()
    {
        var now = Now();
        var checkin = new Checkin
        {
            Id = _newId(),
            Date = DateKeys.Of(now),
            ClockInAt = now,
            UpdatedAt = now,
        };
        // 同时只允许一段进行中的打卡：先结束之前没下班的那段
        Apply(s => s with { Checkins = RecordOps.CloseOpenCheckins(s.Checkins, now).Insert(0, checkin) });
    }

    public void ClockOut() => Apply(s => s with { Checkins = RecordOps.CloseOpenCheckins(s.Checkins, Now()) });

    /// <summary>补卡：插入一条历史打卡。和上班打卡不同，不会结束当前进行中的那段。</summary>
    public void AddCheckin(string clockInAt, string? clockOutAt, string note = "补卡")
    {
        var checkin = new Checkin
        {
            Id = _newId(),
            Date = DateKeys.Of(clockInAt),
            ClockInAt = clockInAt,
            ClockOutAt = clockOutAt,
            Note = note,
            UpdatedAt = Now(),
        };
        Apply(s => s with { Checkins = s.Checkins.Insert(0, checkin) });
    }

    /// <summary>订正打卡时间。日期跟着上班时间重新计算。</summary>
    public void UpdateCheckin(string id, string clockInAt, string? clockOutAt) => Apply(s => s with
    {
        Checkins = RecordOps.UpdateLive(s.Checkins, Now(), c => c.Id != id ? c : c with
        {
            Date = DateKeys.Of(clockInAt),
            ClockInAt = clockInAt,
            ClockOutAt = clockOutAt,
        }),
    });

    /// <summary>番茄钟完成一个专注阶段：记一条专注记录，关联的待办任务变为进行中。</summary>
    public void AddFocusSession(string? taskId, string startedAt, string endedAt, string note)
    {
        var now = Now();
        var entry = new TimeEntry
        {
            Id = _newId(),
            TaskId = taskId,
            Type = TimeEntryTypes.Focus,
            StartedAt = startedAt,
            EndedAt = endedAt,
            Note = note,
            UpdatedAt = now,
        };
        Apply(s => s with
        {
            TimeEntries = s.TimeEntries.Insert(0, entry),
            Tasks = taskId is null ? s.Tasks : RecordOps.UpdateLive(s.Tasks, now, t =>
                t.Id == taskId && t.Status == TaskStatuses.Todo ? t with { Status = TaskStatuses.Doing } : t),
        });
    }

    public void RemoveResources(string taskId, IReadOnlySet<string> resourceIds) => Apply(s => s with
    {
        Tasks = RecordOps.UpdateLive(s.Tasks, Now(), t => t.Id != taskId ? t : t with
        {
            Resources = t.Resources.Where(r => !resourceIds.Contains(r.Id)).ToList(),
        }),
    });

    public void DeleteTimeEntry(string id) => Apply(s => s with
    {
        TimeEntries = RecordOps.Tombstone(s.TimeEntries, Now(), e => e.Id == id),
    });

    public void DeleteCheckin(string id) => Apply(s => s with
    {
        Checkins = RecordOps.Tombstone(s.Checkins, Now(), c => c.Id == id),
    });

    // 清空也是打墓碑：直接清掉的话，另一台设备同步回来时这些记录又会出现
    public void ClearTasks()
    {
        var now = Now();
        Apply(s =>
        {
            var cleared = s.Tasks.Where(RecordOps.IsLive).Select(t => t.Id).ToHashSet();
            return s with
            {
                Tasks = RecordOps.Tombstone(s.Tasks, now, _ => true),
                TimeEntries = RecordOps.DetachTimeEntries(s.TimeEntries, cleared, now),
            };
        });
    }

    public void ClearTimeEntries() => Apply(s => s with { TimeEntries = RecordOps.Tombstone(s.TimeEntries, Now(), _ => true) });

    public void ClearCheckins() => Apply(s => s with { Checkins = RecordOps.Tombstone(s.Checkins, Now(), _ => true) });

    public void ClearAll()
    {
        var now = Now();
        Apply(s => s with
        {
            Tasks = RecordOps.Tombstone(s.Tasks, now, _ => true),
            TimeEntries = RecordOps.Tombstone(s.TimeEntries, now, _ => true),
            Checkins = RecordOps.Tombstone(s.Checkins, now, _ => true),
            LastOpenedResourceId = null,
        });
    }

    /// <summary>只属于本机，不改修改时间，也不参与同步。</summary>
    public void MarkResourceOpened(string resourceId) =>
        Apply(s => s.LastOpenedResourceId == resourceId ? s : s with { LastOpenedResourceId = resourceId });

    /// <summary>当前进行中的专注计时（同时最多一段）。</summary>
    public TimeEntry? ActiveTimer =>
        State.TimeEntries.FirstOrDefault(e => e.DeletedAt is null && e.Type == TimeEntryTypes.Focus && e.EndedAt is null);

    public ImmutableList<WorkTask> LiveTasks => State.Tasks.RemoveAll(t => t.DeletedAt is not null);
}
