using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Domain;

/// <summary>当天打卡状态：还没打卡 / 工作中 / 已下班。</summary>
public abstract record CheckinSummary
{
    public sealed record None : CheckinSummary;
    public sealed record Working(string FirstClockInAt, long WorkedSeconds) : CheckinSummary;
    public sealed record Finished(string FirstClockInAt, string LastClockOutAt, long WorkedSeconds) : CheckinSummary;
}

public sealed record CompletedCheckins(IReadOnlyList<Checkin> Checkins, long TotalSeconds, int Days);

/// <summary>
/// 打卡和任务的统计规则，对应 macOS 版 src/utils.ts。
///
/// 没有下班时间的打卡有两条刻意不同的规则，混用会重新引入已修复的 bug：
/// - 实时视角（仪表盘、时间页、托盘）用 SummarizeCheckins：进行中的那段按“现在”实时累加，
///   包括跨夜还没关闭的那一段。
/// - 回顾性汇总（本月统计）用 SummarizeCompleted：没打下班卡的记录整条不算，
///   否则忘记下班的那一段会一直按“现在”累加下去。
/// </summary>
public static class Summaries
{
    public static long DurationSeconds(string startedAt, string? endedAt, IClock clock)
    {
        var start = Iso.ToUnixMs(startedAt);
        var end = endedAt is null ? clock.UtcNow.ToUnixTimeMilliseconds() : Iso.ToUnixMs(endedAt);
        return Math.Max(0, (long)Math.Round((end - start) / 1000.0, MidpointRounding.AwayFromZero));
    }

    public static CheckinSummary SummarizeCheckins(
        IEnumerable<Checkin> checkins, IClock clock, string? dateKey = null, TimeZoneInfo? zone = null)
    {
        var day = dateKey ?? DateKeys.Today(clock, zone);
        // 进行中的打卡可能是前一天开始的，按“当前这一段”一并算进来
        var relevant = checkins.Where(c => c.Date == day || c.ClockOutAt is null).ToList();
        if (relevant.Count == 0) return new CheckinSummary.None();

        var worked = relevant.Sum(c => DurationSeconds(c.ClockInAt, c.ClockOutAt, clock));
        var first = relevant.MinBy(c => Iso.ToUnixMs(c.ClockInAt))!.ClockInAt;

        if (relevant.Any(c => c.ClockOutAt is null)) return new CheckinSummary.Working(first, worked);

        var last = relevant.MaxBy(c => Iso.ToUnixMs(c.ClockOutAt!))!.ClockOutAt!;
        return new CheckinSummary.Finished(first, last, worked);
    }

    public static CompletedCheckins SummarizeCompleted(IEnumerable<Checkin> checkins, IClock clock)
    {
        var completed = checkins.Where(c => c.ClockOutAt is not null).ToList();
        var total = completed.Sum(c => DurationSeconds(c.ClockInAt, c.ClockOutAt, clock));
        var days = completed.Select(c => c.Date).Distinct().Count();
        return new CompletedCheckins(completed, total, days);
    }

    /// <summary>
    /// 找出所有和其他记录时间重叠的打卡（通常来自两台设备第一次同步合并）。只负责标出来，
    /// 由用户决定保留哪条。首尾相接不算重叠，没有下班时间的视为延伸到无穷远。
    /// </summary>
    public static HashSet<string> FindOverlappingCheckinIds(IEnumerable<Checkin> checkins)
    {
        var ranges = checkins
            .Select(c => (c.Id, Start: Iso.ToUnixMs(c.ClockInAt), End: c.ClockOutAt is null ? long.MaxValue : Iso.ToUnixMs(c.ClockOutAt)))
            .OrderBy(r => r.Start)
            .ToList();

        var overlapping = new HashSet<string>();
        (string Id, long End)? furthest = null;
        foreach (var range in ranges)
        {
            if (furthest is { } f && range.Start < f.End)
            {
                overlapping.Add(range.Id);
                overlapping.Add(f.Id);
            }
            if (furthest is null || range.End > furthest.Value.End) furthest = (range.Id, range.End);
        }
        return overlapping;
    }

    /// <summary>补卡时找出和给定区间重叠的记录（不含 ignoreId 自己）。</summary>
    public static Checkin? FindCheckinOverlap(
        IEnumerable<Checkin> checkins, string clockInAt, string? clockOutAt, string? ignoreId = null)
    {
        var start = Iso.ToUnixMs(clockInAt);
        var end = clockOutAt is null ? long.MaxValue : Iso.ToUnixMs(clockOutAt);
        return checkins.FirstOrDefault(c =>
        {
            if (c.Id == ignoreId) return false;
            var otherStart = Iso.ToUnixMs(c.ClockInAt);
            var otherEnd = c.ClockOutAt is null ? long.MaxValue : Iso.ToUnixMs(c.ClockOutAt);
            return start < otherEnd && otherStart < end;
        });
    }

    public static bool IsToday(string? iso, IClock clock, TimeZoneInfo? zone = null) =>
        iso is not null && DateKeys.Of(iso, zone) == DateKeys.Today(clock, zone);

    public static bool IsOverdue(WorkTask task, IClock clock) =>
        task.DueAt is not null && task.Status != TaskStatuses.Done && Iso.Parse(task.DueAt) < clock.UtcNow;

    public static bool IsDueSoon(string? iso, IClock clock, int days = 7)
    {
        if (iso is null) return false;
        var due = Iso.Parse(iso);
        return due >= clock.UtcNow && due <= clock.UtcNow.AddDays(days);
    }

    /// <summary>未完成在前；都有 DDL 按 DDL 升序；有 DDL 的在前；否则按优先级高到低。</summary>
    public static IReadOnlyList<WorkTask> SortTasks(IEnumerable<WorkTask> tasks) =>
        tasks.Order(Comparer<WorkTask>.Create(CompareTasks)).ToList();

    private static int CompareTasks(WorkTask a, WorkTask b)
    {
        var aDone = a.Status == TaskStatuses.Done;
        var bDone = b.Status == TaskStatuses.Done;
        if (aDone != bDone) return aDone ? 1 : -1;
        if (a.DueAt is not null && b.DueAt is not null) return Iso.ToUnixMs(a.DueAt).CompareTo(Iso.ToUnixMs(b.DueAt));
        if (a.DueAt is not null) return -1;
        if (b.DueAt is not null) return 1;
        return Format.PriorityRank(b.Priority).CompareTo(Format.PriorityRank(a.Priority));
    }

    public static IReadOnlyList<TimeEntry> SortTimeEntries(IEnumerable<TimeEntry> entries) =>
        entries.OrderByDescending(e => Iso.ToUnixMs(e.StartedAt)).ToList();

    /// <summary>当天的专注总时长（所有 focus 记录，含正在进行的）。</summary>
    public static long FocusSecondsToday(IEnumerable<TimeEntry> entries, IClock clock, TimeZoneInfo? zone = null)
    {
        var today = DateKeys.Today(clock, zone);
        return entries
            .Where(e => e.Type == TimeEntryTypes.Focus && DateKeys.Of(e.StartedAt, zone) == today)
            .Sum(e => DurationSeconds(e.StartedAt, e.EndedAt, clock));
    }

    /// <summary>当天完整完成的番茄数（note 为“番茄钟”的专注记录）。</summary>
    public static int PomodorosToday(IEnumerable<TimeEntry> entries, IClock clock, TimeZoneInfo? zone = null)
    {
        var today = DateKeys.Today(clock, zone);
        return entries.Count(e =>
            e.Type == TimeEntryTypes.Focus && e.Note == Pomodoro.PomodoroTimer.FocusNote && DateKeys.Of(e.StartedAt, zone) == today);
    }

    /// <summary>补全 http(s)://，不合法或不是网页地址时返回空字符串。</summary>
    public static string NormalizeUrl(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return "";
        var candidate = System.Text.RegularExpressions.Regex.IsMatch(trimmed, "^[a-zA-Z][a-zA-Z\\d+.-]*:") ? trimmed : $"https://{trimmed}";
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return "";
        return uri.Scheme is "http" or "https" ? uri.AbsoluteUri : "";
    }
}
