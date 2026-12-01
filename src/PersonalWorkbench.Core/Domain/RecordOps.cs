using System.Collections.Immutable;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.Core.Domain;

/// <summary>
/// 记录级操作，对应 macOS 版 src/data/records.ts。两条规则缺一不可，否则同步会出错：
/// 1. 删除只打墓碑（DeletedAt），不真正移除，否则另一台设备同步时会把它“复活”；
/// 2. 每次修改都要盖上新的 UpdatedAt（UpdateLive 会自动做），冲突时靠它判断谁更新。
/// </summary>
public static class RecordOps
{
    public static bool IsLive<T>(T record) where T : ISyncedRecord<T> => record.DeletedAt is null;

    /// <summary>只改动未删除的记录；fn 返回新对象时自动盖上修改时间，返回原对象表示不变。</summary>
    public static ImmutableList<T> UpdateLive<T>(ImmutableList<T> records, string at, Func<T, T> fn)
        where T : class, ISyncedRecord<T>
    {
        var builder = records.ToBuilder();
        var changed = false;
        for (var i = 0; i < builder.Count; i++)
        {
            var record = builder[i];
            if (!IsLive(record)) continue;
            var next = fn(record);
            if (ReferenceEquals(next, record)) continue;
            builder[i] = next.WithUpdatedAt(at);
            changed = true;
        }
        return changed ? builder.ToImmutable() : records;
    }

    /// <summary>给满足条件的未删除记录打墓碑。</summary>
    public static ImmutableList<T> Tombstone<T>(ImmutableList<T> records, string at, Func<T, bool> predicate)
        where T : class, ISyncedRecord<T>
    {
        var builder = records.ToBuilder();
        var changed = false;
        for (var i = 0; i < builder.Count; i++)
        {
            if (IsLive(builder[i]) && predicate(builder[i]))
            {
                builder[i] = builder[i].AsDeleted(at);
                changed = true;
            }
        }
        return changed ? builder.ToImmutable() : records;
    }

    /// <summary>界面用的视图：去掉墓碑。</summary>
    public static WorkbenchState LiveView(WorkbenchState state) => state with
    {
        Tasks = state.Tasks.RemoveAll(task => task.DeletedAt is not null),
        TimeEntries = state.TimeEntries.RemoveAll(entry => entry.DeletedAt is not null),
        Checkins = state.Checkins.RemoveAll(checkin => checkin.DeletedAt is not null),
    };

    /// <summary>结束所有进行中的专注计时（同时只允许一段）。</summary>
    public static ImmutableList<TimeEntry> EndOpenFocus(ImmutableList<TimeEntry> entries, string at) =>
        UpdateLive(entries, at, entry =>
            entry.Type == TimeEntryTypes.Focus && entry.EndedAt is null ? entry with { EndedAt = at } : entry);

    /// <summary>结束所有进行中的打卡（同时只允许一段）。</summary>
    public static ImmutableList<Checkin> CloseOpenCheckins(ImmutableList<Checkin> checkins, string at) =>
        UpdateLive(checkins, at, checkin =>
            checkin.ClockOutAt is null ? checkin with { ClockOutAt = at } : checkin);

    /// <summary>删除任务时把引用它的计时记录解除关联，记录本身保留。</summary>
    public static ImmutableList<TimeEntry> DetachTimeEntries(
        ImmutableList<TimeEntry> entries, IReadOnlySet<string> taskIds, string at) =>
        UpdateLive(entries, at, entry =>
            entry.TaskId is not null && taskIds.Contains(entry.TaskId) ? entry with { TaskId = null } : entry);

    /// <summary>文件/应用资源是否属于别的设备（本机打不开，也不该在本机取消关联）。</summary>
    public static bool IsRemoteResource(TaskResource resource, string? localDeviceId) =>
        resource.Kind != ResourceKinds.Url
        && resource.DeviceId is not null
        && localDeviceId is not null
        && resource.DeviceId != localDeviceId;
}
