using PersonalWorkbench.App.ViewModels;
using PersonalWorkbench.App.Views.Dialogs;
using PersonalWorkbench.Core.Models;
using Wpf.Ui.Controls;

namespace PersonalWorkbench.App.Views;

public sealed record CheckinDraft(string ClockInAt, string? ClockOutAt);

/// <summary>新建任务 / 补卡对话框的入口。校验在视图模型里做，保存按钮只在合法时可点。</summary>
public static class DialogService
{
    public static async Task<TaskInput?> ShowTaskAsync(WorkTask? task = null)
    {
        var content = new TaskDialogContent(task);
        var dialog = new ContentDialog(App.Current.Shell.DialogHost)
        {
            Title = task is null ? "新建任务" : "编辑任务",
            Content = content,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = content.ViewModel.IsValid,
        };
        content.ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TaskDialogViewModel.IsValid))
            {
                dialog.IsPrimaryButtonEnabled = content.ViewModel.IsValid;
            }
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return content.ViewModel.TryBuild(out var input) ? input : null;
    }

    public static async Task<CheckinDraft?> ShowCheckinAsync(Checkin? existing = null)
    {
        var content = new CheckinDialogContent(existing);
        var dialog = new ContentDialog(App.Current.Shell.DialogHost)
        {
            Title = existing is null ? "补卡" : "订正打卡",
            Content = content,
            PrimaryButtonText = existing is null ? "添加" : "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = content.ViewModel.IsValid,
        };
        content.ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CheckinDialogViewModel.IsValid))
            {
                dialog.IsPrimaryButtonEnabled = content.ViewModel.IsValid;
            }
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return content.ViewModel.TryBuild(out var clockInAt, out var clockOutAt, out _)
            ? new CheckinDraft(clockInAt, clockOutAt)
            : null;
    }
}
