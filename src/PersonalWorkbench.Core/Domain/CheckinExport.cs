using System.Globalization;
using System.Text;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Domain;

/// <summary>
/// 打卡记录导出成 CSV（Excel 直接打开）。
///
/// 格式和 macOS 版 <c>src/data/checkinExport.ts</c> 逐字节一致，改这里必须同时改那边，
/// 两边的测试用同一组输入和期望输出：
/// <list type="bullet">
/// <item>UTF-8 带 BOM（否则 Excel 按 GBK 打开，中文乱码），CRLF 换行，RFC 4180 转义。</item>
/// <item>列：日期, 上班时间, 下班时间, 时长（小时）, 补卡, 时间重叠, 备注</item>
/// <item>时间是本地时区的 <c>yyyy-MM-dd HH:mm</c>（跨夜时下班日期自然不同）。</item>
/// <item>时长和“本月统计”同一条规则：没打下班卡的记录时长 0，备注写“未下班”。
///   时长 = 整秒数 / 3600，保留两位小数（中间值进位，和 JS 的 toFixed 一致）。</item>
/// <item>时间重叠按全部打卡记录判断（和打卡历史里的标记一致），不只看导出的这个月。</item>
/// <item>按上班时间升序；最后一行“合计”：已完成记录的总时长、天数。</item>
/// </list>
/// 范围（period）：null = 全部，"yyyy" = 某年，"yyyy-MM" = 某月，按打卡记录的 date 筛选。
/// 时间页的打卡历史列表和导出用同一个 period，看到的就是导出的。
/// </summary>
public static class CheckinExport
{
    public static readonly IReadOnlyList<string> Header = ["日期", "上班时间", "下班时间", "时长（小时）", "补卡", "时间重叠", "备注"];

    /// <summary>年份 + 月份（null 表示不限）合成 period：都不限 → null，只有年 → "yyyy"，年月 → "yyyy-MM"。</summary>
    public static string? Period(int? year, int? month) =>
        year is null ? null
        : month is null ? year.Value.ToString("0000", CultureInfo.InvariantCulture)
        : $"{year.Value:0000}-{month.Value:00}";

    public static IEnumerable<Checkin> Filter(IEnumerable<Checkin> checkins, string? period) =>
        period is null ? checkins : checkins.Where(c => c.Date.StartsWith(period + "-", StringComparison.Ordinal));

    public static string ToCsv(IReadOnlyCollection<Checkin> allLiveCheckins, string? period, TimeZoneInfo? zone = null)
    {
        var overlapping = Summaries.FindOverlappingCheckinIds(allLiveCheckins);
        var selected = Filter(allLiveCheckins, period).OrderBy(c => Iso.ToUnixMs(c.ClockInAt));

        long totalSeconds = 0;
        var days = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<IReadOnlyList<string>> { Header };
        foreach (var checkin in selected)
        {
            var done = checkin.ClockOutAt is not null;
            var seconds = done ? Summaries.DurationSeconds(checkin.ClockInAt, checkin.ClockOutAt, SystemClock.Instance) : 0;
            if (done)
            {
                totalSeconds += seconds;
                days.Add(checkin.Date);
            }
            lines.Add([
                checkin.Date,
                LocalDateTime(checkin.ClockInAt, zone),
                checkin.ClockOutAt is null ? "" : LocalDateTime(checkin.ClockOutAt, zone),
                Hours(seconds),
                checkin.Note == "补卡" ? "是" : "",
                overlapping.Contains(checkin.Id) ? "是" : "",
                done ? "" : "未下班",
            ]);
        }
        lines.Add(["合计", "", "", Hours(totalSeconds), "", "", $"{days.Count} 天"]);

        var builder = new StringBuilder("﻿");
        foreach (var line in lines)
        {
            builder.Append(string.Join(',', line.Select(Escape))).Append("\r\n");
        }
        return builder.ToString();
    }

    /// <summary>有打卡记录的年份（新的在前），再加上今年，供年份下拉框使用。</summary>
    public static IReadOnlyList<int> Years(IEnumerable<Checkin> allLiveCheckins, IClock clock, TimeZoneInfo? zone = null)
    {
        var years = new SortedSet<int>(allLiveCheckins.Select(c => int.Parse(c.Date[..4], CultureInfo.InvariantCulture)))
        {
            int.Parse(DateKeys.Today(clock, zone)[..4], CultureInfo.InvariantCulture),
        };
        return years.Reverse().ToList();
    }

    public static string FileName(string? period) => $"打卡记录_{period ?? "全部"}.csv";

    /// <summary>period 的中文说明：全部 / 2026 年 / 2026 年 11 月。</summary>
    public static string PeriodLabel(string? period) =>
        period is null ? "全部"
        : period.Length == 4 ? $"{period} 年"
        : $"{period[..4]} 年 {int.Parse(period[5..], CultureInfo.InvariantCulture)} 月";

    private static string Hours(long seconds) =>
        // .NET Core 3.0 起定点格式按精确值、中间值远离零舍入，和 JS toFixed(2) 结果一致（测试里有 0.125 的用例）
        (seconds / 3600.0).ToString("0.00", CultureInfo.InvariantCulture);

    private static string LocalDateTime(string iso, TimeZoneInfo? zone) =>
        TimeZoneInfo.ConvertTime(Iso.Parse(iso), zone ?? TimeZoneInfo.Local)
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Escape(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
}
