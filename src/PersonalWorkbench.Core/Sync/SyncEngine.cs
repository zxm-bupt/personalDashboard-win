using System.Text.Json.Nodes;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Sync;

/// <summary>和服务器交换一次：发出请求，返回服务器的 JSON 响应。</summary>
public interface ISyncTransport
{
    Task<JsonNode> ExchangeAsync(JsonObject request, CancellationToken cancellationToken = default);
}

public abstract record SyncOutcome
{
    public sealed record Ok(int Pushed, int Pulled) : SyncOutcome;
    /// <summary>用户拒绝了批量删除：什么都没写入，游标也没前进。</summary>
    public sealed record Paused(int PendingRemovals) : SyncOutcome;
}

public sealed class SyncException(string message) : Exception(message);

/// <summary>
/// 一次完整的同步：推送本机改动、拉取并合并其他设备的改动，直到双方都没有剩余。
/// 对应 macOS 版 src/sync/engine.ts，规则相同：
/// - 推送分批，每批和拉取在同一个请求里完成；
/// - 合并结果和新游标在同一次更新里写入（同一个数据库事务）；
/// - 推送水位线只在全部完成后前进，中途失败下次重推（服务器去重，重推无害）；
/// - 服务器的 serverId 变了（数据被重建），从头全量同步一次；
/// - 一次要删除超过 Merge.MassDeleteThreshold 条本机可见记录时先问用户。
///
/// 不使用 ConfigureAwait(false)：update 回调要回到调用方（UI）线程执行。
/// </summary>
public sealed class SyncEngine(
    ISyncTransport transport,
    Func<WorkbenchState> getState,
    Action<Func<WorkbenchState, WorkbenchState>> update,
    Func<int, Task<bool>> confirmRemovals,
    IClock? clock = null)
{
    /// <summary>防止服务器异常（例如一直返回 more: true）时陷入死循环。</summary>
    private const int MaxRounds = 500;

    private readonly IClock _clock = clock ?? SystemClock.Instance;

    public Task<SyncOutcome> RunAsync(CancellationToken cancellationToken = default) => SyncFrom(false, cancellationToken);

    private async Task<SyncOutcome> SyncFrom(bool fromScratch, CancellationToken cancellationToken)
    {
        var startedAt = Iso.Now(_clock);
        var saved = getState().Sync;
        var knownServerId = fromScratch ? null : saved.ServerId;

        var pending = new Queue<SyncRecord>(Merge.CollectChanges(getState(), fromScratch ? null : saved.PushedUntil));
        var pushed = pending.Count;
        var cursor = fromScratch ? 0 : saved.Cursor ?? 0;
        var removals = 0;
        var removalsApproved = false;
        var pulled = 0;

        for (var round = 0; ; round++)
        {
            if (round >= MaxRounds) throw new SyncException("同步请求次数过多，已中止，请稍后重试");

            var batch = new JsonArray();
            while (batch.Count < Protocol.MaxPushPerRequest && pending.TryDequeue(out var change)) batch.Add(Protocol.ToJson(change));

            var request = new JsonObject { ["protocol"] = Protocol.Version, ["cursor"] = cursor, ["changes"] = batch };
            var (serverId, nextCursor, more, records) = ParseResponse(await transport.ExchangeAsync(request, cancellationToken));

            if (knownServerId is not null && serverId != knownServerId)
            {
                // 服务器数据被重建过：本机记录要全部重新推送，否则那些更早的改动再也不会上传
                if (fromScratch) throw new SyncException("服务器数据在同步过程中发生了变化，请重试");
                return await SyncFrom(true, cancellationToken);
            }

            if (!removalsApproved)
            {
                removals += Merge.CountVisibleRemovals(getState(), records);
                if (removals > Merge.MassDeleteThreshold)
                {
                    if (!await confirmRemovals(removals)) return new SyncOutcome.Paused(removals);
                    removalsApproved = true;
                }
            }

            update(state =>
            {
                var merged = Merge.MergeRemote(state, records).State;
                return merged with { Sync = merged.Sync with { Cursor = nextCursor, ServerId = serverId } };
            });

            cursor = nextCursor;
            pulled += records.Count;
            if (!more && pending.Count == 0) break;
        }

        var finishedAt = Iso.Now(_clock);
        update(state => state with { Sync = state.Sync with { PushedUntil = startedAt, LastSyncAt = finishedAt } });
        return new SyncOutcome.Ok(pushed, pulled);
    }

    private static (string ServerId, long Cursor, bool More, List<SyncRecord> Records) ParseResponse(JsonNode node)
    {
        if (node is not JsonObject response) throw new SyncException("服务器返回的内容无法识别");

        if (response["protocol"] is not JsonValue protocol || protocol.GetValueKind() != System.Text.Json.JsonValueKind.Number
            || !protocol.TryGetValue<int>(out var version) || version != Protocol.Version)
            throw new SyncException("客户端和服务器的同步协议版本不一致，请把两边升级到同一版本");

        var serverId = response["serverId"] is JsonValue sid && sid.GetValueKind() == System.Text.Json.JsonValueKind.String ? sid.GetValue<string>() : "";
        if (serverId.Length == 0) throw new SyncException("服务器没有返回 serverId");

        if (response["cursor"] is not JsonValue c || c.GetValueKind() != System.Text.Json.JsonValueKind.Number
            || !c.TryGetValue<long>(out var cursor) || cursor < 0)
            throw new SyncException("服务器返回的游标不正确");

        if (response["changes"] is not JsonArray changes || response["more"] is not JsonValue m
            || m.GetValueKind() is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False))
            throw new SyncException("服务器返回的内容格式不正确");

        // 任何一条不合法就整批拒绝，不把半份可疑数据写进本地
        var records = new List<SyncRecord>(changes.Count);
        foreach (var change in changes)
        {
            records.Add(Protocol.Parse(change) ?? throw new SyncException("服务器返回了格式不正确的记录"));
        }
        return (serverId, cursor, m.GetValue<bool>(), records);
    }
}
