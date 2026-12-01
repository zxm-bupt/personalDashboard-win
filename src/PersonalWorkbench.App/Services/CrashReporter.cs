using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace PersonalWorkbench.App.Services;

/// <summary>
/// 把未处理的异常写进日志并弹窗提示。WinExe 没有控制台，不这样做的话，启动阶段任何一个异常
/// 都会让进程静默退出——用户只看到“双击没反应”，也拿不到任何可以排查的信息。
/// </summary>
public static class CrashReporter
{
    private static int _reported;

    /// <summary>日志目录：优先放在数据目录下；连数据目录都建不了时退回临时目录。</summary>
    public static string LogDirectory { get; } = ResolveLogDirectory();

    public static void Install(Application app)
    {
        app.DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Report("未处理的异常", e.ExceptionObject as Exception);
        // 后台任务里没人等待的异常只记日志，不弹窗也不结束进程
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("后台任务异常", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>记日志并弹窗。同一个进程只弹一次，避免异常连锁时弹出一串窗口。</summary>
    public static void Report(string stage, Exception? error)
    {
        var path = Write(stage, error);
        if (Interlocked.Exchange(ref _reported, 1) == 1) return;

        var message = new StringBuilder()
            .AppendLine($"个人工作台在“{stage}”时出错，即将退出。")
            .AppendLine()
            .AppendLine(error?.GetType().FullName + ": " + error?.Message)
            .AppendLine()
            .Append(path is null ? "日志写入失败。" : $"详细信息已写入：\n{path}")
            .ToString();
        MessageBox.Show(message, "个人工作台", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Report("运行", e.Exception);
        e.Handled = true;
        Application.Current?.Shutdown(1);
    }

    private static string? Write(string stage, Exception? error)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            var path = Path.Combine(LogDirectory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var text = new StringBuilder()
                .AppendLine($"时间: {DateTime.Now:O}")
                .AppendLine($"阶段: {stage}")
                .AppendLine($"版本: {typeof(CrashReporter).Assembly.GetName().Version}")
                .AppendLine($"系统: {Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})")
                .AppendLine($"程序: {Environment.ProcessPath}")
                .AppendLine()
                .AppendLine(error?.ToString() ?? "(无异常对象)")
                .ToString();
            File.AppendAllText(path, text);
            return path;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ResolveLogDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local)
            ? Path.Combine(Path.GetTempPath(), "PersonalWorkbench", "logs")
            : Path.Combine(local, "PersonalWorkbench", "logs");
    }
}
