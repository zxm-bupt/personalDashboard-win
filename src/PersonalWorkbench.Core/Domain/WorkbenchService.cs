using System.Collections.Immutable;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Storage;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Domain;

/// <summary>
/// 持有完整数据（含墓碑）并提供所有修改操作，对应 macOS 版 src/hooks/useWorkbench.ts。
/// 每次修改都经过 Apply：算出新状态，按引用找出变了的记录，只把它们和变化的设置写进数据库
/// （同一个事务），然后触发 Changed。只在 UI 线程上调用。
/// </summary>
public sealed partial class WorkbenchService
{
    private readonly IWorkbenchRepository _repository;
    private readonly IClock _clock;
    private readonly Func<string> _newId;

    public WorkbenchService(IWorkbenchRepository repository, IClock? clock = null, Func<string>? newId = null)
    {
        _repository = repository;
        _clock = clock ?? SystemClock.Instance;
        _newId = newId ?? (() => Guid.NewGuid().ToString());

        var loaded = repository.Load();
        // 首次启动生成本机 id；旧数据里没有设备归属的文件/应用资源认领为本机资源
        var deviceId = loaded.Sync.DeviceId ?? _newId();
        State = loaded;
        Apply(state => state with
        {
            Tasks = ClaimLegacyResources(state.Tasks, deviceId),
            Sync = state.Sync with { DeviceId = deviceId },
        });
    }

    /// <summary>完整数据，含墓碑。同步用它。</summary>
    public WorkbenchState State { get; private set; }

    /// <summary>去掉墓碑后的视图，界面用它。</summary>
    public WorkbenchState Live => RecordOps.LiveView(State);

    public string DeviceId => State.Sync.DeviceId!;

    public IClock Clock => _clock;

    public event EventHandler? Changed;

    private string Now() => Iso.Now(_clock);

    /// <summary>在最新数据上应用一次更新并落盘。更新返回同一个对象时什么都不做。</summary>
    public void Apply(Func<WorkbenchState, WorkbenchState> updater)
    {
        var previous = State;
        var next = updater(previous);
        if (ReferenceEquals(previous, next)) return;

        _repository.Save(Diff(previous, next));
        State = next;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static StoreChanges Diff(WorkbenchState before, WorkbenchState after)
    {
        var settings = new Dictionary<string, string?>();
        if (before.LastOpenedResourceId != after.LastOpenedResourceId)
            settings[SqliteRepository.KeyLastOpenedResource] = after.LastOpenedResourceId;
        if (before.Sync != after.Sync)
        {
            settings[SqliteRepository.KeyDeviceId] = after.Sync.DeviceId;
            settings[SqliteRepository.KeyCursor] = after.Sync.Cursor?.ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings[SqliteRepository.KeyPushedUntil] = after.Sync.PushedUntil;
            settings[SqliteRepository.KeyLastSyncAt] = after.Sync.LastSyncAt;
            settings[SqliteRepository.KeyServerId] = after.Sync.ServerId;
        }

        return new StoreChanges(
            ChangedRecords(before.Tasks, after.Tasks, t => t.Id),
            ChangedRecords(before.TimeEntries, after.TimeEntries, e => e.Id),
            ChangedRecords(before.Checkins, after.Checkins, c => c.Id),
            settings);
    }

    private static List<T> ChangedRecords<T>(ImmutableList<T> before, ImmutableList<T> after, Func<T, string> id)
        where T : class
    {
        if (ReferenceEquals(before, after)) return [];
        var old = new Dictionary<string, T>(before.Count);
        foreach (var record in before) old[id(record)] = record;
        return after.Where(record => !old.TryGetValue(id(record), out var previous) || !ReferenceEquals(previous, record)).ToList();
    }

    private static ImmutableList<WorkTask> ClaimLegacyResources(ImmutableList<WorkTask> tasks, string deviceId)
    {
        static bool Unclaimed(TaskResource r) => r.Kind != ResourceKinds.Url && r.DeviceId is null;
        if (!tasks.Any(t => t.Resources.Any(Unclaimed))) return tasks;
        return tasks.Select(t => t.Resources.Any(Unclaimed)
            ? t with { Resources = t.Resources.Select(r => Unclaimed(r) ? r with { DeviceId = deviceId } : r).ToList() }
            : t).ToImmutableList();
    }

    /// <summary>
    /// 文件/应用资源记下所属设备。编辑任务时类型和路径都没变就沿用原来的设备；
    /// 改了路径说明指向本机上的新文件，归本机所有。
    /// </summary>
    private List<TaskResource> NormalizeResources(IReadOnlyList<ResourceInput> inputs, IReadOnlyList<TaskResource>? previous = null) =>
        inputs
            .Where(r => r.Title.Trim().Length > 0 && r.Target.Trim().Length > 0)
            .Select(r =>
            {
                var target = r.Target.Trim();
                var old = previous?.FirstOrDefault(p => p.Id == r.Id);
                var unchanged = old is not null && old.Kind == r.Kind && old.Target == target;
                return new TaskResource
                {
                    Id = r.Id ?? _newId(),
                    Kind = r.Kind,
                    Title = r.Title.Trim(),
                    Target = target,
                    DeviceId = r.Kind == ResourceKinds.Url ? null : unchanged ? old!.DeviceId : DeviceId,
                    Extra = unchanged ? old!.Extra : null,
                };
            })
            .ToList();
}
