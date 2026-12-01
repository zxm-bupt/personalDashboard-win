using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using PersonalWorkbench.Core.Domain;
using PersonalWorkbench.Core.Models;

namespace PersonalWorkbench.App.Services;

/// <summary>
/// 打开任务资源：网页用默认浏览器，文件和程序用 ShellExecute。
/// 规则和 macOS 版一致：别的电脑上加的文件/应用不能打开，也不能“取消关联”——
/// 那条删除会同步回去，把原设备上本来有效的资源删掉。
/// </summary>
public sealed class ResourceLauncher(WorkbenchService workbench)
{
    public bool IsRemote(TaskResource resource) => RecordOps.IsRemoteResource(resource, workbench.DeviceId);

    public void Open(WorkTask task, TaskResource resource)
    {
        if (IsRemote(resource))
        {
            MessageBox.Show(
                "这个文件或应用是在另一台电脑上添加的，本机打不开。",
                "无法打开", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (resource.Kind == ResourceKinds.Url)
        {
            var url = Summaries.NormalizeUrl(resource.Target);
            if (url.Length == 0)
            {
                MessageBox.Show("这个链接看起来不是有效的网页地址。", "无法打开", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            workbench.MarkResourceOpened(resource.Id);
            Launch(url);
            return;
        }

        workbench.MarkResourceOpened(resource.Id);
        if (!File.Exists(resource.Target) && !Directory.Exists(resource.Target))
        {
            var answer = MessageBox.Show(
                $"找不到「{resource.Title}」：\n{resource.Target}\n\n要从这个任务中取消关联吗？",
                "资源不存在", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes)
            {
                workbench.RemoveResources(task.Id, new HashSet<string> { resource.Id });
            }
            return;
        }

        Launch(resource.Target);
    }

    /// <summary>打开任务里所有本机可用的资源。</summary>
    public void OpenAll(WorkTask task)
    {
        foreach (var resource in task.Resources)
        {
            if (IsRemote(resource)) continue;
            Open(task, resource);
        }
    }

    private static void Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            MessageBox.Show($"无法打开：{error.Message}", "打开失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>选择要关联的文件；取消返回 null。</summary>
    public static string? PickFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择文件",
            Filter = "所有文件|*.*",
            CheckFileExists = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>选择要关联的程序或快捷方式；取消返回 null。</summary>
    public static string? PickApp()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择应用程序",
            Filter = "程序 (*.exe;*.lnk)|*.exe;*.lnk|所有文件|*.*",
            CheckFileExists = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
