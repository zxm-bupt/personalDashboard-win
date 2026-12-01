using System.IO;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Pomodoro;
using PersonalWorkbench.Core.Storage;
using PersonalWorkbench.Core.Sync;

namespace PersonalWorkbench.App.Services;

/// <summary>整个应用共用的服务，在 App.OnStartup 里创建一次。</summary>
public sealed class AppServices
{
    private static AppServices? _current;

    public required SqliteRepository Repository { get; init; }
    public required WorkbenchService Workbench { get; init; }
    public required PomodoroTimer Pomodoro { get; init; }
    public required SyncSettings SyncSettings { get; init; }
    public required SyncController Sync { get; init; }
    public required ToastService Toasts { get; init; }
    public required ResourceLauncher Launcher { get; init; }
    public required string DataDirectory { get; init; }

    public string DatabasePath => Path.Combine(DataDirectory, "workbench.sqlite3");

    public static AppServices Current => _current ?? throw new InvalidOperationException("服务尚未初始化");

    public static void Initialize(AppServices services) => _current = services;
}
