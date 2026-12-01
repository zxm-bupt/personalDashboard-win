using CommunityToolkit.Mvvm.ComponentModel;
using PersonalWorkbench.App.Services;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;
using PersonalWorkbench.Core.Time;

namespace PersonalWorkbench.App.ViewModels;

/// <summary>
/// 补卡 / 订正打卡。规则和 macOS 版一致：下班时间不晚于上班时间视为跨夜，顺延一天；
/// 和其他打卡重叠时不允许保存（首尾相接可以）；历史记录不能填到未来。
/// </summary>
public sealed class CheckinDialogViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Checkin? _existing;

    private DateTime? _date;
    private string _clockInTime;
    private string _clockOutTime;

    public CheckinDialogViewModel(Checkin? existing, AppServices services)
    {
        _existing = existing;
        _services = services;

        var now = TimeZoneInfo.ConvertTime(services.Workbench.Clock.UtcNow, TimeZoneInfo.Local);
        if (existing is null)
        {
            _date = now.Date;
            _clockInTime = "09:00";
            _clockOutTime = now.TimeOfDay > TimeSpan.FromHours(9) ? now.ToString("HH:mm") : "18:00";
        }
        else
        {
            var start = TimeZoneInfo.ConvertTime(Iso.Parse(existing.ClockInAt), TimeZoneInfo.Local);
            _date = start.Date;
            _clockInTime = start.ToString("HH:mm");
            _clockOutTime = existing.ClockOutAt is { } outAt
                ? TimeZoneInfo.ConvertTime(Iso.Parse(outAt), TimeZoneInfo.Local).ToString("HH:mm")
                : "";
        }
    }

    public bool IsEditing => _existing is not null;

    public DateTime? Date
    {
        get => _date;
        set
        {
            if (SetProperty(ref _date, value)) RaiseValidity();
        }
    }

    public string ClockInTime
    {
        get => _clockInTime;
        set
        {
            if (SetProperty(ref _clockInTime, value ?? "")) RaiseValidity();
        }
    }

    public string ClockOutTime
    {
        get => _clockOutTime;
        set
        {
            if (SetProperty(ref _clockOutTime, value ?? "")) RaiseValidity();
        }
    }

    public bool IsValid => TryBuild(out _, out _, out _);

    public string ErrorText => TryBuild(out _, out _, out var error) ? "" : error;

    private void RaiseValidity()
    {
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(ErrorText));
    }

    public bool TryBuild(out string clockInAt, out string? clockOutAt, out string error)
    {
        clockInAt = "";
        clockOutAt = null;
        error = "";

        if (Date is not { } date)
        {
            error = "请选择日期。";
            return false;
        }

        var dateKey = date.ToString("yyyy-MM-dd");
        if (DateKeys.Combine(dateKey, ClockInTime.Trim()) is not { } start)
        {
            error = "上班时间格式不正确，请用 HH:mm。";
            return false;
        }

        var now = _services.Workbench.Clock.UtcNow;
        if (Iso.Parse(start) > now.AddMinutes(1))
        {
            error = "上班时间不能晚于现在。";
            return false;
        }

        string? end = null;
        if (!string.IsNullOrWhiteSpace(ClockOutTime))
        {
            if (DateKeys.Combine(dateKey, ClockOutTime.Trim()) is not { } endAt)
            {
                error = "下班时间格式不正确，请用 HH:mm。";
                return false;
            }
            // 下班不晚于上班，说明跨过了午夜
            if (Iso.Parse(endAt) <= Iso.Parse(start)) endAt = Iso.AddDays(endAt, 1);
            if (Iso.Parse(endAt) > now.AddMinutes(1))
            {
                error = "下班时间不能晚于现在。";
                return false;
            }
            end = endAt;
        }
        else if (_existing is null)
        {
            error = "请填写下班时间；如果还没下班，请直接打卡而不是补卡。";
            return false;
        }

        var overlap = Summaries.FindCheckinOverlap(_services.Workbench.Live.Checkins, start, end, _existing?.Id);
        if (overlap is not null)
        {
            var overlapEnd = overlap.ClockOutAt is null ? "进行中" : Format.Time(overlap.ClockOutAt);
            error = $"和已有的打卡重叠：{Format.Date(overlap.ClockInAt)} {Format.Time(overlap.ClockInAt)} – {overlapEnd}。";
            return false;
        }

        clockInAt = start;
        clockOutAt = end;
        return true;
    }
}
