using System.IO;
using BthBuddy;
using YolingOS.Avalonia;

internal static partial class Checks
{
    private static void ReviewPreferences(ThemeKind theme)
    {
        using var temp = new TemporaryWallpapers();
        string config = temp.FileName("settings.ini");
        var defaults = Settings.Load(config);
        Check(defaults.FirstRun && !defaults.AutoScan && !defaults.Summary && defaults.NotifyUsb,
            "first session uses passive discovery");
        Settings result = null;
        var welcome = new PreferencesWindow(defaults, saved => result = saved, config);
        welcome.Show();
        Pump();
        Check(welcome.Apply.Content is "开始使用" && welcome.AutoScan.IsChecked == false, "welcome and scan choice");
        foreach (var scale in Scales) Save((Avalonia.Controls.Control)welcome.Content, scale, $"{theme}-welcome-{scale * 100}");
        welcome.AutoScan.IsChecked = true;
        Click(welcome.Cancel);
        Check(!File.Exists(config) && result == null && !defaults.AutoScan, "cancel welcome writes nothing");

        var edit = new PreferencesWindow(defaults, saved => result = saved, config);
        edit.Show();
        Pump();
        edit.AutoScan.IsChecked = true;
        edit.AutoUpdate.IsChecked = false;
        edit.NotifyUsb.IsChecked = false;
        edit.NotifyConnected.IsChecked = false;
        edit.NotifyNew.IsChecked = false;
        edit.Summary.IsChecked = true;
        Click(edit.Apply);
        var saved = Settings.Load(config);
        Check(result != null && !result.FirstRun && !saved.FirstRun && saved.Summary && saved.AutoScan &&
              !saved.NotifyUsb && !saved.NotifyConnected && !saved.NotifyNew, "all notification preferences persist");
        Check(!saved.AutoUpdate && defaults.AutoUpdate, "automatic checks can be disabled");
        var options = new PreferencesWindow(saved, _ => throw new Exception("Unexpected commit"), config);
        options.Show();
        Pump();
        Check(options.Apply.Content is "保存设置", "returning user");
        Check(options.UpdateRow.IsVisible && options.AutoUpdate.IsChecked == false, "manual updates remain available");
        foreach (var scale in Scales) Save((Avalonia.Controls.Control)options.Content, scale, $"{theme}-preferences-{scale * 100}");
        options.NotifyUsb.IsChecked = true;
        Click(options.Cancel);
        Check(!Settings.Load(config).NotifyUsb, "cancel preserves preferences");
        File.WriteAllText(config, "autoscan=True\ntheme=Light\n");
        var legacy = Settings.Load(config);
        Check(!legacy.FirstRun && legacy.AutoScan && legacy.Theme == ThemeKind.Light && legacy.Summary && legacy.AutoUpdate,
            "legacy preferences preserved");
        File.WriteAllText(config, "unknown=1\ntheme=999\nautoscan=garbled");
        Check(Settings.Load(config).FirstRun && !Settings.Load(config).AutoScan, "invalid config safe defaults");
        string path = @"X:\Example App\设备助手.exe";
        Check(Startup.Matches("\"" + path + "\"", path) && !Startup.Matches(path + ".other", path) &&
            !Startup.Matches(null, path), "startup ownership is exact");
        var description = DiagnosticLog.Describe(new IOException("private-user private-address"), "Verify");
        Check(!description.Contains("private") && description.Contains("IOException"), "exception redaction");
        var log = temp.FileName("devicebuddy.log");
        File.WriteAllText(log, new string('x', DiagnosticLog.MaxBytes));
        DiagnosticLog.Write(description, Path.GetDirectoryName(log));
        Check(File.Exists(log + ".1") && new FileInfo(log).Length < 512, "bounded logs");
    }
}
