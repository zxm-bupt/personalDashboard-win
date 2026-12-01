using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.Core.Storage;

/// <summary>一次落盘的改动：变化了的记录 + 要写入的设置（值为 null 表示删除该键）。</summary>
public sealed record StoreChanges(
    IReadOnlyList<WorkTask> Tasks,
    IReadOnlyList<TimeEntry> TimeEntries,
    IReadOnlyList<Checkin> Checkins,
    IReadOnlyDictionary<string, string?> Settings)
{
    public bool IsEmpty => Tasks.Count == 0 && TimeEntries.Count == 0 && Checkins.Count == 0 && Settings.Count == 0;
}

public interface IWorkbenchRepository
{
    WorkbenchState Load();
    void Save(StoreChanges changes);
    string? GetSetting(string key);
    void SetSetting(string key, string? value);
}

/// <summary>
/// SQLite 存储。每条记录以完整 JSON 存在 records 表里，和同步服务器的存法一样：
/// 所有字段（包括 macOS 版以后新增、这边还不认识的字段）都能原样保留。
/// 同一次改动里的记录和设置（例如同步游标）在同一个事务里写入，不会出现
/// “游标前进了但拉下来的数据没存上”。
/// </summary>
public sealed class SqliteRepository : IWorkbenchRepository, IDisposable
{
    internal const string KindTask = "task";
    internal const string KindTimeEntry = "timeEntry";
    internal const string KindCheckin = "checkin";

    public const string KeyLastOpenedResource = "last_opened_resource_id";
    public const string KeyDeviceId = "device_id";
    public const string KeyCursor = "sync_cursor";
    public const string KeyPushedUntil = "sync_pushed_until";
    public const string KeyLastSyncAt = "sync_last_at";
    public const string KeyServerId = "sync_server_id";

    private const int SchemaVersion = 1;

    private readonly SqliteConnection _connection;

    public SqliteRepository(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        _connection.Open();
        Initialize();
    }

    private void Initialize()
    {
        Execute("PRAGMA journal_mode = WAL;");
        var version = Convert.ToInt32(Scalar("PRAGMA user_version;"));
        if (version >= SchemaVersion) return;

        using var transaction = _connection.BeginTransaction();
        Execute(
            """
            CREATE TABLE IF NOT EXISTS records (
                kind TEXT NOT NULL,
                id TEXT NOT NULL,
                data TEXT NOT NULL,
                PRIMARY KEY (kind, id)
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """, transaction);
        Execute($"PRAGMA user_version = {SchemaVersion};", transaction);
        transaction.Commit();
    }

    public WorkbenchState Load()
    {
        var tasks = ImmutableList.CreateBuilder<WorkTask>();
        var entries = ImmutableList.CreateBuilder<TimeEntry>();
        var checkins = ImmutableList.CreateBuilder<Checkin>();

        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "SELECT kind, data FROM records";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var data = reader.GetString(1);
                switch (reader.GetString(0))
                {
                    case KindTask: tasks.Add(JsonSerializer.Deserialize<WorkTask>(data, Json.Options)!); break;
                    case KindTimeEntry: entries.Add(JsonSerializer.Deserialize<TimeEntry>(data, Json.Options)!); break;
                    case KindCheckin: checkins.Add(JsonSerializer.Deserialize<Checkin>(data, Json.Options)!); break;
                }
            }
        }

        return new WorkbenchState
        {
            // 和 macOS 版一样新记录在前
            Tasks = tasks.OrderByDescending(t => t.CreatedAt, StringComparer.Ordinal).ToImmutableList(),
            TimeEntries = entries.OrderByDescending(e => e.StartedAt, StringComparer.Ordinal).ToImmutableList(),
            Checkins = checkins.OrderByDescending(c => c.ClockInAt, StringComparer.Ordinal).ToImmutableList(),
            LastOpenedResourceId = GetSetting(KeyLastOpenedResource),
            Sync = new SyncMeta
            {
                DeviceId = GetSetting(KeyDeviceId),
                Cursor = long.TryParse(GetSetting(KeyCursor), out var cursor) ? cursor : null,
                PushedUntil = GetSetting(KeyPushedUntil),
                LastSyncAt = GetSetting(KeyLastSyncAt),
                ServerId = GetSetting(KeyServerId),
            },
        };
    }

    public void Save(StoreChanges changes)
    {
        if (changes.IsEmpty) return;

        using var transaction = _connection.BeginTransaction();
        foreach (var task in changes.Tasks) Upsert(KindTask, task.Id, JsonSerializer.Serialize(task, Json.Options), transaction);
        foreach (var entry in changes.TimeEntries) Upsert(KindTimeEntry, entry.Id, JsonSerializer.Serialize(entry, Json.Options), transaction);
        foreach (var checkin in changes.Checkins) Upsert(KindCheckin, checkin.Id, JsonSerializer.Serialize(checkin, Json.Options), transaction);
        foreach (var (key, value) in changes.Settings) WriteSetting(key, value, transaction);
        transaction.Commit();
    }

    public string? GetSetting(string key)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string? value) => WriteSetting(key, value, null);

    /// <summary>值为 null 时删除这个键。settings.value 是 NOT NULL，不能写 NULL。</summary>
    private void WriteSetting(string key, string? value, SqliteTransaction? transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        if (value is null)
        {
            command.CommandText = "DELETE FROM settings WHERE key = $key";
        }
        else
        {
            command.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";
            command.Parameters.AddWithValue("$value", value);
        }
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }

    private void Upsert(string kind, string id, string data, SqliteTransaction transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO records (kind, id, data) VALUES ($kind, $id, $data) " +
            "ON CONFLICT (kind, id) DO UPDATE SET data = excluded.data";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$data", data);
        command.ExecuteNonQuery();
    }

    /// <summary>生成一份一致的备份（WAL 模式下直接复制文件可能漏掉未合并的数据）。</summary>
    public void BackupTo(string path)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "VACUUM INTO $path";
        command.Parameters.AddWithValue("$path", path);
        command.ExecuteNonQuery();
    }

    private void Execute(string sql, SqliteTransaction? transaction = null)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>全项目共用的 JSON 设置：字段名由 [JsonPropertyName] 指定，null 字段照常输出（和 macOS 版一致）。</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
    };
}
