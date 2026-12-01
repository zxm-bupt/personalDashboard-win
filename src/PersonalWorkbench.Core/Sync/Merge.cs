using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Storage;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Sync;

public sealed record MergeResult(WorkbenchState State, int Applied, int RemovesVisible);

/// <summary>收集本机改动、合并远端记录，对应 macOS 版 src/sync/merge.ts。纯函数。</summary>
public static class Merge
{
    /// <summary>推送水位线往前多推一段，系统时间被往回调了一点也不会漏推；重复推送无害。</summary>
    public static readonly TimeSpan PushOverlap = TimeSpan.FromSeconds(60);

    /// <summary>一次同步要删除的本机可见记录超过这个数时，先让用户确认。</summary>
    public const int MassDeleteThreshold = 20;

    public static SyncRecord ToSync(WorkTask task) => Encode(SyncKinds.Task, task.Id, task.UpdatedAt, task.DeletedAt, task);
    public static SyncRecord ToSync(TimeEntry entry) => Encode(SyncKinds.TimeEntry, entry.Id, entry.UpdatedAt, entry.DeletedAt, entry);
    public static SyncRecord ToSync(Checkin checkin) => Encode(SyncKinds.Checkin, checkin.Id, checkin.UpdatedAt, checkin.DeletedAt, checkin);

    private static SyncRecord Encode<T>(string kind, string id, string updatedAt, string? deletedAt, T record) =>
        new(kind, id, updatedAt, deletedAt, JsonSerializer.SerializeToNode(record, Json.Options)!.AsObject());

    /// <summary>远端记录写回本地时，以外层的 updatedAt / deletedAt 为准。</summary>
    private static T Decode<T>(SyncRecord remote)
    {
        var data = (JsonObject)remote.Data.DeepClone();
        data["updatedAt"] = remote.UpdatedAt;
        data["deletedAt"] = remote.DeletedAt;
        return data.Deserialize<T>(Json.Options) ?? throw new JsonException($"无法解析 {remote.Kind} {remote.Id}");
    }

    /// <summary>需要推送的记录：修改时间不早于（水位线 − 重叠时间）的全部记录，包括墓碑。从没同步过时推送全部。</summary>
    public static List<SyncRecord> CollectChanges(WorkbenchState state, string? pushedUntil)
    {
        var since = pushedUntil is null ? long.MinValue : Iso.ToUnixMs(pushedUntil) - (long)PushOverlap.TotalMilliseconds;
        bool Due(string updatedAt) => Iso.ToUnixMs(updatedAt) >= since;

        var changes = new List<SyncRecord>();
        changes.AddRange(state.Tasks.Where(t => Due(t.UpdatedAt)).Select(ToSync));
        changes.AddRange(state.TimeEntries.Where(e => Due(e.UpdatedAt)).Select(ToSync));
        changes.AddRange(state.Checkins.Where(c => Due(c.UpdatedAt)).Select(ToSync));
        return changes;
    }

    /// <summary>
    /// 把服务器返回的记录合并进本地：按 id 对齐，远端更新才覆盖（和服务端同一条规则）。
    /// 没有任何变化时返回原来的 state 对象，调用方据此避免无意义的保存和再次同步。
    /// </summary>
    public static MergeResult MergeRemote(WorkbenchState state, IReadOnlyList<SyncRecord> remote)
    {
        var applied = 0;
        var removesVisible = 0;

        ImmutableList<T> MergeInto<T>(ImmutableList<T> current, string kind, Func<T, SyncRecord> toSync, Func<T, string> id)
            where T : class
        {
            var incoming = remote.Where(r => r.Kind == kind).ToList();
            if (incoming.Count == 0) return current;

            var builder = current.ToBuilder();
            var index = new Dictionary<string, int>(builder.Count);
            for (var i = 0; i < builder.Count; i++) index[id(builder[i])] = i;
            var changed = false;

            foreach (var record in incoming)
            {
                var exists = index.TryGetValue(record.Id, out var position);
                if (exists)
                {
                    var local = toSync(builder[position]);
                    if (!Protocol.IsNewer(record, local)) continue;
                    if (local.DeletedAt is null && record.DeletedAt is not null) removesVisible++;
                    builder[position] = Decode<T>(record);
                }
                else
                {
                    index[record.Id] = builder.Count;
                    builder.Add(Decode<T>(record));
                }
                applied++;
                changed = true;
            }
            return changed ? builder.ToImmutable() : current;
        }

        var tasks = MergeInto(state.Tasks, SyncKinds.Task, ToSync, t => t.Id);
        var entries = MergeInto(state.TimeEntries, SyncKinds.TimeEntry, ToSync, e => e.Id);
        var checkins = MergeInto(state.Checkins, SyncKinds.Checkin, ToSync, c => c.Id);

        if (applied == 0) return new MergeResult(state, 0, removesVisible);
        return new MergeResult(state with { Tasks = tasks, TimeEntries = entries, Checkins = checkins }, applied, removesVisible);
    }

    /// <summary>只统计、不合并：在真正删除之前先问用户。</summary>
    public static int CountVisibleRemovals(WorkbenchState state, IReadOnlyList<SyncRecord> remote) =>
        MergeRemote(state, remote).RemovesVisible;
}
