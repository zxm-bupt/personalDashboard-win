using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Tests;

/// <summary>
/// 和 macOS 版 tests/checkinExport.test.ts 同一组数据、同一份期望输出（逐字节一致）。
/// 输入按所选时区的本地时间构造，期望值也是本地时间，所以换哪个时区结果都一样。
/// </summary>
public class CheckinExportTests
{
    private const string Header = "﻿日期,上班时间,下班时间,时长（小时）,补卡,时间重叠,备注\r\n";
    private const string November =
        "2026-11-03,2026-11-03 09:00,2026-11-03 18:30,9.50,,,\r\n" +
        "2026-11-04,2026-11-04 22:00,2026-11-05 02:15,4.25,是,,\r\n" +
        "2026-11-10,2026-11-10 08:00,2026-11-10 10:00,2.00,,是,\r\n" +
        "2026-11-10,2026-11-10 09:00,,0.00,,是,未下班\r\n" +
        "2026-11-20,2026-11-20 12:00,2026-11-20 12:07,0.13,,是,\r\n";

    public static TheoryData<string> Zones => ["Asia/Shanghai", "America/Los_Angeles", "UTC"];

    private static string Local(TimeZoneInfo zone, int y, int mo, int d, int h, int mi, int sec = 0)
    {
        var wall = new DateTime(y, mo, d, h, mi, sec, DateTimeKind.Unspecified);
        return Iso.Format(new DateTimeOffset(wall, zone.GetUtcOffset(wall)));
    }

    private static Checkin Shift(string id, string date, string inAt, string? outAt, string note = "") => new()
    {
        Id = id,
        Date = date,
        ClockInAt = inAt,
        ClockOutAt = outAt,
        Note = note,
        UpdatedAt = inAt,
    };

    // c 没打下班卡，按现有规则视为延伸到无穷远，所以和之后的 d、e、f 都算时间重叠（打卡历史里也是这样标的）
    private static List<Checkin> Data(TimeZoneInfo z) =>
    [
        Shift("e", "2026-12-01", Local(z, 2026, 12, 1, 9, 0), Local(z, 2026, 12, 1, 17, 0)),
        Shift("c", "2026-11-10", Local(z, 2026, 11, 10, 9, 0), null),
        Shift("a", "2026-11-03", Local(z, 2026, 11, 3, 9, 0), Local(z, 2026, 11, 3, 18, 30)),
        Shift("b", "2026-11-04", Local(z, 2026, 11, 4, 22, 0), Local(z, 2026, 11, 5, 2, 15), "补卡"),
        Shift("d", "2026-11-10", Local(z, 2026, 11, 10, 8, 0), Local(z, 2026, 11, 10, 10, 0)),
        // 7 分 30 秒 = 0.125 小时，正好是舍入的中间值：两边都要进位成 0.13
        Shift("f", "2026-11-20", Local(z, 2026, 11, 20, 12, 0), Local(z, 2026, 11, 20, 12, 7, 30)),
    ];

    [Theory]
    [MemberData(nameof(Zones))]
    public void ExportsOneMonth(string zoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        Assert.Equal(Header + November + "合计,,,15.88,,,4 天\r\n", CheckinExport.ToCsv(Data(zone), "2026-11", zone));
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public void ExportsAll(string zoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        Assert.Equal(
            Header + November + "2026-12-01,2026-12-01 09:00,2026-12-01 17:00,8.00,,是,\r\n" + "合计,,,23.88,,,5 天\r\n",
            CheckinExport.ToCsv(Data(zone), null, zone));
    }

    [Fact]
    public void EmptyMonthHasHeaderAndTotalOnly()
    {
        var zone = TimeZoneInfo.Utc;
        Assert.Equal(Header + "合计,,,0.00,,,0 天\r\n", CheckinExport.ToCsv(Data(zone), "2026-10", zone));
    }

    [Fact]
    public void ExportsOneYear()
    {
        var zone = TimeZoneInfo.Utc;
        Assert.Equal(
            Header + November + "2026-12-01,2026-12-01 09:00,2026-12-01 17:00,8.00,,是,\r\n" + "合计,,,23.88,,,5 天\r\n",
            CheckinExport.ToCsv(Data(zone), "2026", zone));
        Assert.Equal(Header + "合计,,,0.00,,,0 天\r\n", CheckinExport.ToCsv(Data(zone), "2025", zone));
    }

    [Fact]
    public void PeriodFromYearAndMonthFiltersList()
    {
        Assert.Null(CheckinExport.Period(null, null));
        Assert.Null(CheckinExport.Period(null, 11));
        Assert.Equal("2026", CheckinExport.Period(2026, null));
        Assert.Equal("2026-03", CheckinExport.Period(2026, 3));
        Assert.Equal("2026-11", CheckinExport.Period(2026, 11));
        var data = Data(TimeZoneInfo.Utc);
        Assert.Equal(["a", "b", "c", "d", "f"], CheckinExport.Filter(data, "2026-11").Select(c => c.Id).Order());
        Assert.Equal(["e"], CheckinExport.Filter(data, "2026-12").Select(c => c.Id));
        Assert.Equal(6, CheckinExport.Filter(data, "2026").Count());
        Assert.Equal(6, CheckinExport.Filter(data, null).Count());
    }

    [Fact]
    public void YearsIncludeCurrentYearNewestFirst()
    {
        var zone = TimeZoneInfo.Utc;
        Assert.Equal([2027, 2026], CheckinExport.Years(Data(zone), new FakeClock("2027-01-15T12:00:00.000Z"), zone));
        Assert.Equal([2026], CheckinExport.Years([], new FakeClock("2026-12-01T12:00:00.000Z"), zone));
    }

    [Fact]
    public void FileNamesAndLabels()
    {
        Assert.Equal("打卡记录_2026-11.csv", CheckinExport.FileName("2026-11"));
        Assert.Equal("打卡记录_2026.csv", CheckinExport.FileName("2026"));
        Assert.Equal("打卡记录_全部.csv", CheckinExport.FileName(null));
        Assert.Equal("2026 年 3 月", CheckinExport.PeriodLabel("2026-03"));
        Assert.Equal("2026 年", CheckinExport.PeriodLabel("2026"));
        Assert.Equal("全部", CheckinExport.PeriodLabel(null));
    }
}
