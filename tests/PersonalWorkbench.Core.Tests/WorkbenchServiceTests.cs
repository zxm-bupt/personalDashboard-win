using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Storage;

namespace PersonalWorkbench.Core.Tests;

public sealed class WorkbenchServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly FakeClock _clock = new();

    public void Dispose() => _db.Dispose();

    private static TaskInput Input(string title, params ResourceInput[] resources) =>
        new(title, "", null, Priorities.Medium, resources);

    [Fact]
    public void First_start_creates_a_device_id_and_persists_it()
    {
        var (service, repository) = Services.Create(_db, _clock);
        var id = service.DeviceId;
        repository.Dispose();

        var (reopened, _) = Services.Create(_db, _clock, prefix: "other");
        Assert.Equal(id, reopened.DeviceId);
    }

    [Fact]
    public void Delete_writes_a_tombstone_and_hides_the_task_from_the_live_view()
    {
        var (service, _) = Services.Create(_db, _clock);
        var task = service.CreateTask(Input("写周报"));
        var deletedAt = _clock.Tick();

        service.DeleteTask(task.Id);

        var stored = Assert.Single(service.State.Tasks);
        Assert.Equal(deletedAt, stored.DeletedAt);
        Assert.Equal(deletedAt, stored.UpdatedAt);
        Assert.Empty(service.Live.Tasks);
    }

    [Fact]
    public void Every_edit_stamps_updatedAt_and_tombstones_are_not_edited_again()
    {
        var (service, _) = Services.Create(_db, _clock);
        var task = service.CreateTask(Input("一"));
        var editedAt = _clock.Tick();
        service.ToggleTaskDone(task.Id);
        Assert.Equal(editedAt, service.State.Tasks[0].UpdatedAt);
        Assert.Equal(TaskStatuses.Done, service.State.Tasks[0].Status);

        service.DeleteTask(task.Id);
        var afterDelete = service.State.Tasks[0];
        _clock.Tick();
        service.ToggleTaskDone(task.Id);
        Assert.Same(afterDelete, service.State.Tasks[0]);
    }

    [Fact]
    public void Clock_in_closes_any_open_shift_first()
    {
        var (service, _) = Services.Create(_db, _clock);
        service.ClockIn();
        var second = _clock.Tick(60);
        service.ClockIn();

        var open = service.Live.Checkins.Where(c => c.ClockOutAt is null).ToList();
        Assert.Single(open);
        Assert.Equal(second, service.Live.Checkins.Single(c => c.ClockOutAt is not null).ClockOutAt);
    }

    [Fact]
    public void Retroactive_check_in_does_not_close_the_current_shift()
    {
        var (service, _) = Services.Create(_db, _clock);
        service.ClockIn();
        service.AddCheckin("2026-10-30T01:00:00.000Z", "2026-10-30T09:00:00.000Z");

        Assert.Equal(2, service.Live.Checkins.Count);
        Assert.Single(service.Live.Checkins, c => c.ClockOutAt is null);
        Assert.Equal("补卡", service.Live.Checkins.Single(c => c.ClockOutAt is not null).Note);
    }

    [Fact]
    public void Deleting_a_task_detaches_its_time_entries_but_keeps_them()
    {
        var (service, _) = Services.Create(_db, _clock);
        var task = service.CreateTask(Input("一"));
        service.AddFocusSession(task.Id, "2026-11-01T00:00:00.000Z", "2026-11-01T00:25:00.000Z", "番茄钟");
        Assert.Equal(TaskStatuses.Doing, service.Live.Tasks[0].Status);

        service.DeleteTask(task.Id);

        var entry = Assert.Single(service.Live.TimeEntries);
        Assert.Null(entry.TaskId);
    }

    [Fact]
    public void Clear_all_tombstones_everything_instead_of_removing_it()
    {
        var (service, _) = Services.Create(_db, _clock);
        service.CreateTask(Input("一"));
        service.ClockIn();
        service.ClearAll();

        Assert.Empty(service.Live.Tasks);
        Assert.Empty(service.Live.Checkins);
        Assert.All(service.State.Tasks, t => Assert.NotNull(t.DeletedAt));
        Assert.All(service.State.Checkins, c => Assert.NotNull(c.DeletedAt));
    }

    [Fact]
    public void File_resources_belong_to_this_device_and_keep_their_owner_when_unchanged()
    {
        var (service, _) = Services.Create(_db, _clock);
        var task = service.CreateTask(Input("一",
            new ResourceInput(null, ResourceKinds.File, "文档", @"C:\a.pdf"),
            new ResourceInput(null, ResourceKinds.Url, "网页", "https://example.com/")));
        Assert.Equal(service.DeviceId, task.Resources[0].DeviceId);
        Assert.Null(task.Resources[1].DeviceId);

        // 模拟这个资源来自另一台设备
        service.Apply(s => s with { Tasks = s.Tasks.SetItem(0, s.Tasks[0] with { Resources = [s.Tasks[0].Resources[0] with { DeviceId = "mac-a" }] }) });
        var resource = service.State.Tasks[0].Resources[0];

        service.UpdateTask(task.Id, Input("一（改名）", new ResourceInput(resource.Id, resource.Kind, "改个名字", resource.Target)));
        Assert.Equal("mac-a", service.State.Tasks[0].Resources[0].DeviceId);

        service.UpdateTask(task.Id, Input("一", new ResourceInput(resource.Id, resource.Kind, "文档", @"C:\b.pdf")));
        Assert.Equal(service.DeviceId, service.State.Tasks[0].Resources[0].DeviceId);
    }

    [Fact]
    public void Everything_survives_a_reload_including_null_settings()
    {
        var (service, repository) = Services.Create(_db, _clock);
        var task = service.CreateTask(Input("写周报"));
        service.MarkResourceOpened("r1");
        service.ClearAll(); // 把 LastOpenedResourceId 置空：要删除这个键，而不是写入 NULL
        service.Apply(s => s with { Sync = s.Sync with { Cursor = 42, ServerId = "srv" } });
        repository.Dispose();

        var reloaded = new SqliteRepository(_db.PathFor()).Load();
        var stored = Assert.Single(reloaded.Tasks);
        Assert.Equal(task.Id, stored.Id);
        Assert.NotNull(stored.DeletedAt);
        Assert.Null(reloaded.LastOpenedResourceId);
        Assert.Equal(42, reloaded.Sync.Cursor);
        Assert.Equal("srv", reloaded.Sync.ServerId);
    }

    [Fact]
    public void Unknown_fields_from_a_newer_client_survive_storage()
    {
        var (service, repository) = Services.Create(_db, _clock);
        var json = """{"id":"t1","title":"一","createdAt":"2026-11-01T00:00:00.000Z","updatedAt":"2026-11-01T00:00:00.000Z","futureField":{"x":1}}""";
        var task = System.Text.Json.JsonSerializer.Deserialize<WorkTask>(json, Json.Options)!;
        service.Apply(s => s with { Tasks = s.Tasks.Add(task) });
        repository.Dispose();

        var reloaded = new SqliteRepository(_db.PathFor()).Load().Tasks.Single();
        Assert.Contains("futureField", System.Text.Json.JsonSerializer.Serialize(reloaded, Json.Options));
    }
}
