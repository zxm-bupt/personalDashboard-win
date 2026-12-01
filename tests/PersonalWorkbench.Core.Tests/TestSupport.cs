using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Storage;
using PersonalWorkbench.Core.Sync;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Tests;

/// <summary>可以手动拨动的时钟。</summary>
public sealed class FakeClock(string start = "2026-11-01T01:00:00.000Z") : IClock
{
    public DateTimeOffset UtcNow { get; set; } = Iso.Parse(start);

    public string Tick(double minutes = 1)
    {
        UtcNow = UtcNow.AddMinutes(minutes);
        return Iso.Format(UtcNow);
    }

    public void AdvanceSeconds(double seconds) => UtcNow = UtcNow.AddSeconds(seconds);
}

public sealed class PlainTokenProtector : ITokenProtector
{
    public string Protect(string token) => "p:" + token;
    public string Unprotect(string protectedToken) => protectedToken[2..];
}

/// <summary>临时目录里的 SQLite 数据库，测试结束自动删除。</summary>
public sealed class TempDatabase : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pw-tests-").FullName;

    public string PathFor(string name = "workbench.sqlite3") => Path.Combine(_dir, name);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}

public static class Ids
{
    /// <summary>可预测的 id 生成器：id-1、id-2……</summary>
    public static Func<string> Sequential(string prefix = "id")
    {
        var next = 0;
        return () => $"{prefix}-{++next}";
    }
}

public static class Services
{
    public static (WorkbenchService Service, SqliteRepository Repository) Create(TempDatabase db, FakeClock clock, string name = "workbench.sqlite3", string prefix = "id")
    {
        var repository = new SqliteRepository(db.PathFor(name));
        return (new WorkbenchService(repository, clock, Ids.Sequential(prefix)), repository);
    }
}
