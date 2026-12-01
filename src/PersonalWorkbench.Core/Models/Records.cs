using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PersonalWorkbench.Core.Models;

// 数据模型和 macOS 版（personalDashboard 仓库的 src/types.ts）一一对应：JSON 字段名、取值、
// 时间格式都必须一致，因为两边通过同一台同步服务器交换这些记录。
//
// 时间一律是 ISO 8601 UTC 字符串，格式和 JavaScript 的 toISOString() 相同
// （2026-12-01T08:30:00.000Z），用 Iso.Now / Iso.Format 生成，不要自己拼。
//
// [JsonExtensionData] 用来保留不认识的字段：macOS 版以后新增字段时，这边不会在下一次同步把它们丢掉。

public static class Priorities
{
    public const string Low = "low";
    public const string Medium = "medium";
    public const string High = "high";
    public const string Urgent = "urgent";

    public static readonly ImmutableArray<string> All = [Urgent, High, Medium, Low];
}

public static class TaskStatuses
{
    public const string Todo = "todo";
    public const string Doing = "doing";
    public const string Done = "done";
}

public static class ResourceKinds
{
    public const string Url = "url";
    public const string File = "file";
    public const string App = "app";
}

public static class TimeEntryTypes
{
    public const string Focus = "focus";
    public const string Checkin = "checkin";
}

public sealed record TaskResource
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("kind")] public required string Kind { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("target")] public required string Target { get; init; }

    /// <summary>
    /// 添加这个文件/应用资源的设备。路径只在那台电脑上有效，所以别的设备上不能打开，
    /// 也不能“取消关联”（否则删除会同步回原设备）。网页链接为 null。
    /// </summary>
    [JsonPropertyName("deviceId")] public string? DeviceId { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>参与同步的记录：updatedAt 判断谁更新，deletedAt 不为空表示已删除（墓碑）。</summary>
public interface ISyncedRecord<TSelf> where TSelf : ISyncedRecord<TSelf>
{
    string Id { get; }
    string UpdatedAt { get; }
    string? DeletedAt { get; }
    TSelf WithUpdatedAt(string at);
    TSelf AsDeleted(string at);
}

public sealed record WorkTask : ISyncedRecord<WorkTask>
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("description")] public string Description { get; init; } = "";
    [JsonPropertyName("dueAt")] public string? DueAt { get; init; }
    [JsonPropertyName("priority")] public string Priority { get; init; } = Priorities.Medium;
    [JsonPropertyName("status")] public string Status { get; init; } = TaskStatuses.Todo;
    [JsonPropertyName("resources")] public IReadOnlyList<TaskResource> Resources { get; init; } = [];
    [JsonPropertyName("createdAt")] public required string CreatedAt { get; init; }
    [JsonPropertyName("updatedAt")] public required string UpdatedAt { get; init; }
    [JsonPropertyName("deletedAt")] public string? DeletedAt { get; init; }
    [JsonPropertyName("completedAt")] public string? CompletedAt { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }

    public WorkTask WithUpdatedAt(string at) => this with { UpdatedAt = at };
    public WorkTask AsDeleted(string at) => this with { DeletedAt = at, UpdatedAt = at };
}

public sealed record TimeEntry : ISyncedRecord<TimeEntry>
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("taskId")] public string? TaskId { get; init; }
    [JsonPropertyName("type")] public string Type { get; init; } = TimeEntryTypes.Focus;
    [JsonPropertyName("startedAt")] public required string StartedAt { get; init; }
    [JsonPropertyName("endedAt")] public string? EndedAt { get; init; }
    [JsonPropertyName("note")] public string Note { get; init; } = "";
    [JsonPropertyName("updatedAt")] public required string UpdatedAt { get; init; }
    [JsonPropertyName("deletedAt")] public string? DeletedAt { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }

    public TimeEntry WithUpdatedAt(string at) => this with { UpdatedAt = at };
    public TimeEntry AsDeleted(string at) => this with { DeletedAt = at, UpdatedAt = at };
}

public sealed record Checkin : ISyncedRecord<Checkin>
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    /// <summary>上班时间所在的本地日期 yyyy-MM-dd。</summary>
    [JsonPropertyName("date")] public required string Date { get; init; }
    [JsonPropertyName("clockInAt")] public required string ClockInAt { get; init; }
    [JsonPropertyName("clockOutAt")] public string? ClockOutAt { get; init; }
    [JsonPropertyName("note")] public string Note { get; init; } = "";
    [JsonPropertyName("updatedAt")] public required string UpdatedAt { get; init; }
    [JsonPropertyName("deletedAt")] public string? DeletedAt { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }

    public Checkin WithUpdatedAt(string at) => this with { UpdatedAt = at };
    public Checkin AsDeleted(string at) => this with { DeletedAt = at, UpdatedAt = at };
}

/// <summary>只属于本机的同步状态，本身不参与同步。</summary>
public sealed record SyncMeta
{
    public string? DeviceId { get; init; }
    /// <summary>已经从服务器拿到的最大序号；null 表示还没同步过。</summary>
    public long? Cursor { get; init; }
    /// <summary>推送水位线：上次成功同步开始的时刻，之后改过的记录下次要推送。</summary>
    public string? PushedUntil { get; init; }
    public string? LastSyncAt { get; init; }
    /// <summary>上次同步的服务器数据库 id。变了说明服务器被重建，要全量重新同步。</summary>
    public string? ServerId { get; init; }
}

/// <summary>完整数据（含墓碑）。界面用 RecordOps.LiveView 去掉墓碑后的视图。</summary>
public sealed record WorkbenchState
{
    public ImmutableList<WorkTask> Tasks { get; init; } = [];
    public ImmutableList<TimeEntry> TimeEntries { get; init; } = [];
    public ImmutableList<Checkin> Checkins { get; init; } = [];
    public string? LastOpenedResourceId { get; init; }
    public SyncMeta Sync { get; init; } = new();
}

public sealed record ResourceInput(string? Id, string Kind, string Title, string Target);

public sealed record TaskInput(
    string Title,
    string Description,
    string? DueAt,
    string Priority,
    IReadOnlyList<ResourceInput> Resources);
