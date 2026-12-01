using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.Core.Tests;

public class SummariesTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    private static Checkin Shift(string id, string inAt, string? outAt) => new()
    {
        Id = id,
        Date = DateKeys.Of(inAt, Utc),
        ClockInAt = inAt,
        ClockOutAt = outAt,
        UpdatedAt = outAt ?? inAt,
    };

    [Fact]
    public void A_finished_day_keeps_showing_its_span_and_total()
    {
        var clock = new FakeClock("2026-11-01T20:00:00.000Z");
        var summary = Summaries.SummarizeCheckins(
            [Shift("a", "2026-11-01T01:00:00.000Z", "2026-11-01T04:00:00.000Z"), Shift("b", "2026-11-01T05:00:00.000Z", "2026-11-01T10:00:00.000Z")],
            clock, zone: Utc);

        var finished = Assert.IsType<CheckinSummary.Finished>(summary);
        Assert.Equal("2026-11-01T01:00:00.000Z", finished.FirstClockInAt);
        Assert.Equal("2026-11-01T10:00:00.000Z", finished.LastClockOutAt);
        Assert.Equal("8 小时", Format.Duration(finished.WorkedSeconds));
    }

    [Fact]
    public void An_open_shift_from_yesterday_still_counts_as_working()
    {
        var clock = new FakeClock("2026-11-02T01:00:00.000Z");
        var summary = Summaries.SummarizeCheckins([Shift("a", "2026-11-01T22:00:00.000Z", null)], clock, zone: Utc);
        Assert.Equal(3 * 3600, Assert.IsType<CheckinSummary.Working>(summary).WorkedSeconds);
    }

    [Fact]
    public void Monthly_totals_ignore_shifts_without_a_clock_out()
    {
        var clock = new FakeClock("2026-11-26T00:00:00.000Z");
        var result = Summaries.SummarizeCompleted(
        [
            Shift("a", "2026-11-02T01:00:00.000Z", "2026-11-02T10:00:00.000Z"),
            Shift("b", "2026-11-03T01:00:00.000Z", "2026-11-03T09:00:00.000Z"),
            Shift("forgot", "2026-11-04T01:00:00.000Z", null),
        ], clock);

        Assert.Equal(2, result.Days);
        Assert.Equal("17 小时", Format.Duration(result.TotalSeconds));
    }

    [Fact]
    public void Overlapping_check_ins_are_marked_and_touching_ones_are_not()
    {
        var overlapping = Summaries.FindOverlappingCheckinIds(
        [
            Shift("a", "2026-11-01T01:00:00.000Z", "2026-11-01T05:00:00.000Z"),
            Shift("b", "2026-11-01T04:00:00.000Z", "2026-11-01T06:00:00.000Z"),
            Shift("c", "2026-11-01T06:00:00.000Z", "2026-11-01T07:00:00.000Z"),
        ]);
        Assert.Equal(["a", "b"], overlapping.Order());
    }

    [Fact]
    public void Retroactive_check_in_overlap_check_ignores_the_record_being_edited()
    {
        Checkin[] existing = [Shift("a", "2026-11-01T01:00:00.000Z", "2026-11-01T05:00:00.000Z")];
        Assert.NotNull(Summaries.FindCheckinOverlap(existing, "2026-11-01T04:00:00.000Z", "2026-11-01T06:00:00.000Z"));
        Assert.Null(Summaries.FindCheckinOverlap(existing, "2026-11-01T05:00:00.000Z", "2026-11-01T06:00:00.000Z"));
        Assert.Null(Summaries.FindCheckinOverlap(existing, "2026-11-01T04:00:00.000Z", "2026-11-01T06:00:00.000Z", ignoreId: "a"));
    }

    [Fact]
    public void Date_and_time_combine_in_local_time()
    {
        Assert.Equal("2026-10-15T01:30:00.000Z", DateKeys.Combine("2026-10-15", "09:30", Shanghai));
        Assert.Null(DateKeys.Combine("2026-10-15", "25:00", Shanghai));
        Assert.Null(DateKeys.Combine("2026-10-15", "9:3", Shanghai));
        Assert.Null(DateKeys.Combine("nope", "09:30", Shanghai));
        Assert.Equal("09:30", DateKeys.ToTimeText("2026-10-15T01:30:00.000Z", Shanghai));
        // 本地 0 点 30 分属于前一天的 UTC 时间，但日期按本地算
        Assert.Equal("2026-10-15", DateKeys.Of("2026-10-14T16:30:00.000Z", Shanghai));
    }

    [Fact]
    public void Iso_format_matches_javascript_toISOString()
    {
        Assert.Equal("2026-11-01T01:02:03.004Z", Iso.Format(new DateTimeOffset(2026, 11, 1, 9, 2, 3, 4, TimeSpan.FromHours(8))));
        Assert.True(Iso.IsValid("2026-11-01T01:02:03.004Z"));
        Assert.False(Iso.IsValid("2026-11-01 01:02"));
    }

    [Fact]
    public void Display_strings_match_the_mac_app()
    {
        Assert.Equal("45 秒", Format.Duration(45));
        Assert.Equal("25 分钟", Format.Duration(25 * 60));
        Assert.Equal("2 小时 5 分钟", Format.Duration(125 * 60));
        Assert.Equal("03:07", Format.Clock(187));
        Assert.Equal("11月30日 09:05", Format.DateTime("2026-11-30T01:05:00.000Z", Shanghai));
        Assert.Equal("2026年12月1日星期二", Format.FullDate(Iso.Parse("2026-12-01T02:00:00.000Z"), Shanghai));
    }

    [Fact]
    public void Tasks_sort_like_the_mac_app()
    {
        WorkTask T(string id, string? due, string priority = Priorities.Medium, string status = TaskStatuses.Todo) =>
            new() { Id = id, Title = id, DueAt = due, Priority = priority, Status = status, CreatedAt = "2026-11-01T00:00:00.000Z", UpdatedAt = "2026-11-01T00:00:00.000Z" };

        var sorted = Summaries.SortTasks(
        [
            T("done", "2026-11-01T00:00:00.000Z", status: TaskStatuses.Done),
            T("no-due-low", null, Priorities.Low),
            T("later", "2026-11-05T00:00:00.000Z"),
            T("no-due-urgent", null, Priorities.Urgent),
            T("sooner", "2026-11-02T00:00:00.000Z"),
        ]);
        Assert.Equal(["sooner", "later", "no-due-urgent", "no-due-low", "done"], sorted.Select(t => t.Id));
    }

    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("http://a.b/c", "http://a.b/c")]
    [InlineData("ftp://a.b", "")]
    [InlineData("", "")]
    public void Urls_are_normalized(string input, string expected) => Assert.Equal(expected, Summaries.NormalizeUrl(input));
}
