using System.Text.Json.Nodes;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Storage;
using PersonalWorkbench.Core.Sync;

namespace PersonalWorkbench.Core.Tests;

/// <summary>
/// 内存里的服务器，规则和 macOS 仓库 server/src/store.ts 相同（序号、只收更新的写入、分页、serverId）。
/// 只用来测同步引擎的流程；和真实 Node 服务器的互通另外实测。
/// </summary>
internal sealed class InMemoryServer(int pageSize = 1000) : ISyncTransport
{
    private readonly Dictionary<(string, string), (SyncRecord Record, long Seq)> _rows = [];
    private long _seq;
    public string ServerId { get; private set; } = "server-1";
    public int Requests { get; private set; }

    public void Rebuild()
    {
        _rows.Clear();
        _seq = 0;
        ServerId = "server-2";
    }

    public SyncRecord? Get(string kind, string id) => _rows.TryGetValue((kind, id), out var row) ? row.Record : null;

    public Task<JsonNode> ExchangeAsync(JsonObject request, CancellationToken cancellationToken = default)
    {
        Requests++;
        foreach (var change in request["changes"]!.AsArray())
        {
            var record = Protocol.Parse(change) ?? throw new InvalidOperationException("bad record");
            if (_rows.TryGetValue((record.Kind, record.Id), out var existing) && !Protocol.IsNewer(record, existing.Record)) continue;
            _rows[(record.Kind, record.Id)] = (record, ++_seq);
        }

        var cursor = request["cursor"]!.GetValue<long>();
        var from = cursor > _seq ? 0 : cursor;
        var page = _rows.Values.Where(r => r.Seq > from).OrderBy(r => r.Seq).ToList();
        var more = page.Count > pageSize;
        page = page.Take(pageSize).ToList();

        var changes = new JsonArray();
        foreach (var row in page) changes.Add(Protocol.ToJson(row.Record));
        JsonNode response = new JsonObject
        {
            ["protocol"] = Protocol.Version,
            ["serverId"] = ServerId,
            ["cursor"] = page.Count > 0 ? page[^1].Seq : from,
            ["changes"] = changes,
            ["more"] = more,
            ["serverTime"] = "2026-11-01T00:00:00.000Z",
        };
        return Task.FromResult(response);
    }
}

public sealed class SyncEngineTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly InMemoryServer _server = new(pageSize: 300);

    public void Dispose() => _db.Dispose();

    private sealed class Device
    {
        private readonly InMemoryServer _server;
        public readonly FakeClock Clock = new();
        // 时钟必须是同一个：服务用它盖修改时间，引擎用它算推送水位线
        public readonly WorkbenchService Service;
        public bool ConfirmAnswer = true;
        public readonly List<int> Confirmed = [];

        public Device(TempDatabase db, InMemoryServer server, string name) : this(db, server, name, new FakeClock()) { }

        public Device(TempDatabase db, InMemoryServer server, string name, FakeClock clock)
        {
            _server = server;
            Clock = clock;
            Service = new WorkbenchService(new SqliteRepository(db.PathFor($"{name}.sqlite3")), Clock, Ids.Sequential(name));
        }

        public Task<SyncOutcome> SyncAsync() => new SyncEngine(
            _server,
            () => Service.State,
            Service.Apply,
            count => { Confirmed.Add(count); return Task.FromResult(ConfirmAnswer); },
            Clock).RunAsync();
    }

    private static TaskInput Input(string title) => new(title, "", null, Priorities.Medium, []);

    [Fact]
    public async Task Records_flow_from_one_device_to_another_and_deletes_do_not_come_back()
    {
        var a = new Device(_db, _server, "a");
        var b = new Device(_db, _server, "b");
        var task = a.Service.CreateTask(Input("写周报"));

        Assert.Equal(new SyncOutcome.Ok(1, 1), await a.SyncAsync());
        await b.SyncAsync();
        Assert.Equal("写周报", Assert.Single(b.Service.Live.Tasks).Title);

        // 删除要比创建晚：同一毫秒内按内容决定胜者（两边规则相同），新建的那条会赢
        a.Clock.Tick();
        a.Service.DeleteTask(task.Id);
        await a.SyncAsync();
        await b.SyncAsync();
        await b.SyncAsync();
        await a.SyncAsync();
        Assert.Empty(a.Service.Live.Tasks);
        Assert.Empty(b.Service.Live.Tasks);
    }

    [Fact]
    public async Task Mass_deletes_wait_for_confirmation_and_a_refusal_changes_nothing()
    {
        var a = new Device(_db, _server, "a");
        var b = new Device(_db, _server, "b");
        for (var i = 0; i < 25; i++) a.Service.CreateTask(Input($"任务 {i}"));
        await a.SyncAsync();
        await b.SyncAsync();
        var cursorBefore = b.Service.State.Sync.Cursor;

        a.Clock.Tick();
        a.Service.ClearTasks();
        await a.SyncAsync();

        b.ConfirmAnswer = false;
        Assert.Equal(new SyncOutcome.Paused(25), await b.SyncAsync());
        Assert.Equal(25, b.Service.Live.Tasks.Count);
        Assert.Equal(cursorBefore, b.Service.State.Sync.Cursor);

        b.ConfirmAnswer = true;
        Assert.IsType<SyncOutcome.Ok>(await b.SyncAsync());
        Assert.Empty(b.Service.Live.Tasks);
    }

    [Fact]
    public async Task A_rebuilt_server_gets_everything_pushed_again()
    {
        var a = new Device(_db, _server, "a");
        var task = a.Service.CreateTask(Input("很早以前的任务"));
        await a.SyncAsync();
        a.Clock.Tick(10);
        await a.SyncAsync();

        _server.Rebuild();
        a.Clock.Tick(10);
        Assert.IsType<SyncOutcome.Ok>(await a.SyncAsync());
        Assert.NotNull(_server.Get(SyncKinds.Task, task.Id));
        Assert.Equal("server-2", a.Service.State.Sync.ServerId);
    }

    [Fact]
    public async Task Large_histories_are_pushed_and_pulled_in_batches()
    {
        var a = new Device(_db, _server, "a");
        var b = new Device(_db, _server, "b");
        for (var i = 0; i < 1234; i++) a.Service.CreateTask(Input($"任务 {i}"));

        Assert.Equal(new SyncOutcome.Ok(1234, 1234), await a.SyncAsync());
        await b.SyncAsync();
        Assert.Equal(1234, b.Service.Live.Tasks.Count);
    }

    [Fact]
    public async Task A_sync_with_nothing_new_leaves_the_state_object_untouched_apart_from_metadata()
    {
        var a = new Device(_db, _server, "a");
        a.Service.CreateTask(Input("一"));
        await a.SyncAsync();
        var tasks = a.Service.State.Tasks;
        a.Clock.Tick(10);
        await a.SyncAsync();
        Assert.Same(tasks, a.Service.State.Tasks);
    }

    [Fact]
    public async Task A_malformed_server_record_rejects_the_whole_response()
    {
        var a = new Device(_db, _server, "a");
        var before = a.Service.State;
        var bad = new FakeTransport(new JsonObject
        {
            ["protocol"] = 1, ["serverId"] = "s", ["cursor"] = 1, ["more"] = false,
            ["changes"] = new JsonArray(new JsonObject { ["kind"] = "task", ["id"] = "x" }),
        });
        var engine = new SyncEngine(bad, () => a.Service.State, a.Service.Apply, _ => Task.FromResult(true));
        await Assert.ThrowsAsync<SyncException>(() => engine.RunAsync());
        Assert.Same(before, a.Service.State);
    }

    private sealed class FakeTransport(JsonNode response) : ISyncTransport
    {
        public Task<JsonNode> ExchangeAsync(JsonObject request, CancellationToken cancellationToken = default) => Task.FromResult(response);
    }
}
