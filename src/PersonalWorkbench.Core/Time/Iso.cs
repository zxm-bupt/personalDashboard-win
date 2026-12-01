using System.Globalization;
using System.Text.RegularExpressions;

namespace PersonalWorkbench.Core.Time;

/// <summary>可替换的时钟，测试里用固定时间。</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>
/// ISO 8601 时间戳，格式和 JavaScript 的 Date.prototype.toISOString() 一致：
/// 2026-12-01T08:30:00.000Z。macOS 版和同步服务器都按这个格式校验和比较。
/// </summary>
public static partial class Iso
{
    private const string Pattern = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,3})?Z$")]
    private static partial Regex TimestampRegex();

    public static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(Pattern, CultureInfo.InvariantCulture);

    public static string Now(IClock clock) => Format(clock.UtcNow);

    /// <summary>和服务器 protocol.ts 的 isIsoTimestamp 同样的规则。</summary>
    public static bool IsValid(string? value) =>
        value is not null && TimestampRegex().IsMatch(value) && TryParse(value, out _);

    public static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static bool TryParse(string? value, out DateTimeOffset result) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out result);

    public static long ToUnixMs(string value) => Parse(value).ToUnixTimeMilliseconds();

    public static string AddDays(string iso, int days) => Format(Parse(iso).AddDays(days));
}

/// <summary>按本地时区取日期（yyyy-MM-dd），和 macOS 版 toDateKey 一样不是 UTC 日期。</summary>
public static class DateKeys
{
    public static string Of(DateTimeOffset instant, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(instant, zone ?? TimeZoneInfo.Local)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Of(string iso, TimeZoneInfo? zone = null) => Of(Iso.Parse(iso), zone);

    public static string Today(IClock clock, TimeZoneInfo? zone = null) => Of(clock.UtcNow, zone);

    /// <summary>把本地日期 + HH:mm 合成 ISO 时间；格式不合法返回 null。</summary>
    public static string? Combine(string dateKey, string time, TimeZoneInfo? zone = null)
    {
        if (!DateOnly.TryParseExact(dateKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return null;
        }

        var parts = time.Trim().Split(':');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || parts[1].Length != 2 || hours > 23 || minutes > 59)
        {
            return null;
        }

        var local = date.ToDateTime(new TimeOnly(hours, minutes), DateTimeKind.Unspecified);
        var tz = zone ?? TimeZoneInfo.Local;
        // 夏令时跳过的那一段本地时间不存在，按 macOS 版 Date 构造函数的行为顺延
        if (tz.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        var utc = TimeZoneInfo.ConvertTimeToUtc(local, tz);
        return Iso.Format(new DateTimeOffset(utc, TimeSpan.Zero));
    }

    /// <summary>ISO 时间转成本地 HH:mm，给时间输入框用。</summary>
    public static string ToTimeText(string iso, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(Iso.Parse(iso), zone ?? TimeZoneInfo.Local)
            .ToString("HH:mm", CultureInfo.InvariantCulture);
}
