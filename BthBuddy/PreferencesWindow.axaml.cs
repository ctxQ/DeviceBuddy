using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;

namespace BthBuddy;

internal partial class PreferencesWindow : Window
{
    private const string Home = "https://github.com/ctxQ/DeviceBuddy";
    internal PreferencesWindow(Settings settings, Action<Settings> saved, string configPath = null,
        UpdateService updates = null, Func<string> blocked = null)
    {
        InitializeComponent();
        if (Screens.Primary is { } screen)
        {
            MaxHeight = Math.Max(MinHeight, screen.WorkingArea.Height / screen.Scaling - 60);
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling);
        }
        bool first = settings.FirstRun;
        Title = first ? "欢迎使用设备助手" : "偏好设置与关于 · 设备助手";
        Heading.Text = first ? "欢迎使用设备助手" : "偏好设置与关于";
        VersionText.Text = "v" + typeof(Program).Assembly.GetName().Version.ToString(3);
        Intro.Text = first
            ? "开始后，设备助手会在系统托盘运行。双击图标查看设备，右击可更换壁纸、调整设置或退出。首次使用默认关闭开机启动和壁纸切换。"
            : "双击托盘图标查看设备，右击可更换壁纸或退出。关闭通知不影响设备列表。";
        AutoUpdate.IsChecked = settings.AutoUpdate;
        PreferDownloadMirror.IsChecked = settings.PreferDownloadMirror;
        UpdateRow.IsVisible = !first;
        AutoScan.IsChecked = settings.AutoScan;
        TouchpadOnStart.IsChecked = settings.TouchpadOnStart;
        NotifyNew.IsChecked = settings.NotifyNew;
        NotifyConnected.IsChecked = settings.NotifyConnected;
        NotifyUsb.IsChecked = settings.NotifyUsb;
        Summary.IsChecked = settings.Summary;
        Apply.Content = first ? "开始使用" : "保存设置";
        Cancel.Content = first ? "退出" : "取消";
        Cancel.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Apply.Click += (_, _) =>
        {
            var edited = settings.Copy();
            edited.AutoUpdate = AutoUpdate.IsChecked == true;
            edited.PreferDownloadMirror = PreferDownloadMirror.IsChecked == true;
            edited.AutoScan = AutoScan.IsChecked == true;
            edited.TouchpadOnStart = TouchpadOnStart.IsChecked == true;
            edited.NotifyNew = NotifyNew.IsChecked == true;
            edited.NotifyConnected = NotifyConnected.IsChecked == true;
            edited.NotifyUsb = NotifyUsb.IsChecked == true;
            edited.Summary = Summary.IsChecked == true;
            if (!edited.TrySave(configPath))
            {
                ShowError("无法写入用户设置目录，请检查可用空间和写入权限后重试。");
                return;
            }
            saved(edited);
            Close();
        };
        if (updates != null)
        {
            string Blocked() => AutoUpdate.IsChecked != settings.AutoUpdate || AutoScan.IsChecked != settings.AutoScan ||
                PreferDownloadMirror.IsChecked != settings.PreferDownloadMirror ||
                TouchpadOnStart.IsChecked != settings.TouchpadOnStart ||
                NotifyNew.IsChecked != settings.NotifyNew || NotifyConnected.IsChecked != settings.NotifyConnected ||
                NotifyUsb.IsChecked != settings.NotifyUsb || Summary.IsChecked != settings.Summary
                ? "请先保存偏好设置或撤销更改，再更新。" : blocked?.Invoke();
            void Refresh()
            {
                UpdateStatus.Text = updates.Status;
                Updates.Content = updates.ActionText;
                Updates.Classes.Set("primary", updates.Available != null && !updates.Busy);
                Updates.IsEnabled = !updates.Restarting;
                DeviceOptions.IsEnabled = AutoUpdate.IsEnabled = PreferDownloadMirror.IsEnabled =
                    TouchpadOnStart.IsEnabled = Apply.IsEnabled = Cancel.IsEnabled = !updates.Installing;
            }
            updates.Changed += Refresh;
            Refresh();
            Updates.Click += async (_, _) =>
            {
                if (updates.Busy) updates.Cancel();
                else await updates.RunAsync(false, Blocked, settings.PreferDownloadMirror);
            };
            Closing += (_, e) =>
            {
                if (updates.Installing && !updates.Restarting)
                {
                    e.Cancel = true;
                    updates.Cancel();
                }
                else if (updates.Restarting && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true;
            };
            Closed += (_, _) => updates.Changed -= Refresh;
        }
        Releases.Click += (_, _) => Open(Home + "/releases/latest");
        Help.Click += (_, _) => Open(Home + "#readme");
        Logs.Click += (_, _) => Open(DiagnosticLog.Folder);
    }

    private void Open(string target)
    {
        try
        {
            if (target == DiagnosticLog.Folder) Directory.CreateDirectory(target);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Program.LogError(ex);
            ShowError("无法打开该位置，请检查系统的默认应用设置。");
        }
    }

    private void ShowError(string message)
    {
        Warning.Text = message;
        Warning.IsVisible = true;
    }
}
