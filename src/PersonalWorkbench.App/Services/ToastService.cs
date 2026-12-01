using Microsoft.Toolkit.Uwp.Notifications;
using PersonalWorkbench.Core.Pomodoro;

namespace PersonalWorkbench.App.Services;

/// <summary>
/// 系统通知（Windows 11 的 toast）。文案由 Core 的 PhaseCompleted.Describe() 生成，
/// 和应用内提醒弹窗共用同一份，保证两边说法不会走样。
/// 点击按钮只发动作、不把窗口拉到前台，用户可以继续留在别的应用里开始下一阶段。
/// </summary>
public sealed class ToastService
{
    public const string ArgumentAction = "action";
    public const string ArgumentPhase = "phase";
    public const string ActionStartNext = "start-next";

    public void ShowPhaseComplete(PhaseCompleted completed)
    {
        var (title, body, action) = completed.Describe();
        new ToastContentBuilder()
            .AddText(title)
            .AddText(body)
            .AddButton(new ToastButton()
                .SetContent(action)
                .AddArgument(ArgumentAction, ActionStartNext)
                .AddArgument(ArgumentPhase, PomodoroTimer.PhaseToken(completed.Next)))
            .Show();
    }

    public void ShowInfo(string title, string body) =>
        new ToastContentBuilder().AddText(title).AddText(body).Show();
}
