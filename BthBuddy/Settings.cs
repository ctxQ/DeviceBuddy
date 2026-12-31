using System;
using System.IO;
using YolingOS.Avalonia;

namespace BthBuddy;

internal sealed class Settings
{
    internal static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BthBuddy", "settings.ini");

    internal bool AutoScan;
    internal bool AutoUpdate = true;
    internal bool PreferDownloadMirror = true;
    internal bool TouchpadOnStart;
    internal ThemeKind Theme = ThemeKind.Dark;
    internal bool NotifyNew = true;
    internal bool NotifyConnected = true;
    internal bool NotifyUsb = true;
    internal bool Summary;
    internal bool FirstRun = true;

    internal static Settings Load(string path = null)
    {
        path ??= FilePath;
        var settings = new Settings();
        try
        {
            if (!File.Exists(path)) return settings;
            bool modern = false;
            foreach (string line in File.ReadAllLines(path))
            {
                var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (pair.Length != 2) continue;
                var key = pair[0].ToLowerInvariant();
                string value = pair[1];
                if (key == "theme" && Enum.TryParse<ThemeKind>(value, true, out var theme) && Enum.IsDefined(theme))
                    settings.Theme = theme;
                if (!bool.TryParse(value, out bool enabled)) continue;
                switch (key)
                {
                    case "configured": modern = enabled; break;
                    case "autoscan": settings.AutoScan = enabled; settings.FirstRun = false; break;
                    case "notifynew": settings.NotifyNew = enabled; break;
                    case "notifyconnected": settings.NotifyConnected = enabled; break;
                    case "notifyusb": settings.NotifyUsb = enabled; break;
                    case "autoupdate": settings.AutoUpdate = enabled; break;
                    case "preferdownloadmirror": settings.PreferDownloadMirror = enabled; break;
                    case "touchpadonstart": settings.TouchpadOnStart = enabled; break;
                    case "summary": settings.Summary = enabled; break;
                }
            }
            if (modern) settings.FirstRun = false;
            else if (!settings.FirstRun) settings.Summary = true; // 旧版启动时默认显示摘要
            return settings;
        }
        catch (Exception ex) { Program.LogError(ex); return new Settings(); }
    }

    internal Settings Copy() => (Settings)MemberwiseClone();

    internal bool TrySave(string path = null)
    {
        path ??= FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllLines(temp, new[] {
                "configured=True", "autoscan=" + AutoScan, "theme=" + Theme,
                "notifynew=" + NotifyNew, "notifyconnected=" + NotifyConnected,
                "notifyusb=" + NotifyUsb, "summary=" + Summary, "autoupdate=" + AutoUpdate,
                "touchpadonstart=" + TouchpadOnStart, "preferdownloadmirror=" + PreferDownloadMirror
            });
            File.Move(temp, path, overwrite: true);
            FirstRun = false;
            return true;
        }
        catch (Exception ex) { Program.LogError(ex); return false; }
    }

    internal void Save()
    {
        if (!TrySave()) NoticeIsland.Desktop.Show("无法保存偏好，本次设置将在退出后失效。", ToastKind.Warning);
    }
}

internal static class DiagnosticLog
{
    private static readonly object Gate = new();
    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BthBuddy", "Logs");
    internal const int MaxBytes = 512 * 1024;

    internal static string Describe(Exception ex, string source) =>
        $"{source} {ex.GetType().Name} HRESULT=0x{ex.HResult:X8}";

    internal static void Write(string line, string folder = null)
    {
        try
        {
            lock (Gate)
            {
                folder ??= Folder;
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "devicebuddy.log");
                if (File.Exists(path) && new FileInfo(path).Length >= MaxBytes)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
        }
        catch (Exception) { /* 日志写入失败时不能再次记录同一异常。 */ }
    }
}
