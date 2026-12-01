using System.Globalization;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.Core.Time;

/// <summary>界面上的中文时间和时长文字，措辞和 macOS 版 src/utils.ts 保持一致。</summary>
public static class Format
{
    private static readonly CultureInfo ZhCn = CultureInfo.GetCultureInfo("zh-CN");

    private static DateTimeOffset Local(string iso, TimeZoneInfo? zone) =>
        TimeZoneInfo.ConvertTime(Iso.Parse(iso), zone ?? TimeZoneInfo.Local);

    public static string PriorityLabel(string priority) => priority switch
    {
        Priorities.Urgent => "紧急",
        Priorities.High => "高",
        Priorities.Low => "低",
        _ => "中",
    };

    public static int PriorityRank(string priority) => priority switch
    {
        Priorities.Urgent => 4,
        Priorities.High => 3,
        Priorities.Low => 1,
        _ => 2,
    };

    public static string StatusLabel(string status) => status switch
    {
        TaskStatuses.Done => "已完成",
        TaskStatuses.Doing => "进行中",
        _ => "待办",
    };

    /// <summary>09:05</summary>
    public static string Time(string iso, TimeZoneInfo? zone = null) =>
        Local(iso, zone).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>11月30日</summary>
    public static string Date(string? iso, TimeZoneInfo? zone = null)
    {
        if (iso is null) return "未设置";
        var local = Local(iso, zone);
        return $"{local.Month}月{local.Day}日";
    }

    /// <summary>11月30日 09:05</summary>
    public static string DateTime(string? iso, TimeZoneInfo? zone = null) =>
        iso is null ? "未设置 DDL" : $"{Date(iso, zone)} {Time(iso, zone)}";

    /// <summary>2026年12月1日星期二</summary>
    public static string FullDate(DateTimeOffset instant, TimeZoneInfo? zone = null)
    {
        var local = TimeZoneInfo.ConvertTime(instant, zone ?? TimeZoneInfo.Local);
        return $"{local.Year}年{local.Month}月{local.Day}日{ZhCn.DateTimeFormat.GetDayName(local.DayOfWeek)}";
    }

    /// <summary>番茄钟倒计时 mm:ss。</summary>
    public static string Clock(long seconds)
    {
        var safe = Math.Max(0, seconds);
        return $"{safe / 60:00}:{safe % 60:00}";
    }

    /// <summary>45 秒 / 25 分钟 / 2 小时 / 2 小时 5 分钟</summary>
    public static string Duration(long seconds)
    {
        if (seconds < 60) return $"{Math.Max(0, seconds)} 秒";
        var minutes = seconds / 60;
        if (minutes < 60) return $"{minutes} 分钟";
        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest > 0 ? $"{hours} 小时 {rest} 分钟" : $"{hours} 小时";
    }

    public static string DueLabel(string? dueAt, bool done, IClock clock, TimeZoneInfo? zone = null)
    {
        if (dueAt is null) return "无 DDL";
        if (done) return $"完成于 {Date(dueAt, zone)}";
        if (Iso.Parse(dueAt) < clock.UtcNow) return $"已逾期 {Date(dueAt, zone)}";
        if (DateKeys.Of(dueAt, zone) == DateKeys.Today(clock, zone)) return $"今天 {Time(dueAt, zone)}";
        return DateTime(dueAt, zone);
    }
}
