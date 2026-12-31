using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>限定同一进程的设备列表和壁纸设置，不更改任何偏好。</summary>
internal static class InstalledChecks
{
    private delegate bool VisitWindow(IntPtr hwnd, IntPtr context);
    [DllImport("user32")] private static extern bool EnumWindows(VisitWindow visit, IntPtr context);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int owner);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int capacity);

    // The recovery helper runs the same executable but has no Avalonia UI.
    private static Process RunningHost(string path)
    {
        var ids = new HashSet<int>();
        EnumWindows((hwnd,_) =>
        {
            var name = new StringBuilder(96);
            if (GetClassNameW(hwnd,name,name.Capacity)>0 && name.ToString().StartsWith("AvaloniaMessageWindow",StringComparison.Ordinal))
            {
                GetWindowThreadProcessId(hwnd,out int owner);
                ids.Add(owner);
            }
            return true;
        },IntPtr.Zero);
        return Process.GetProcessesByName("设备助手").Single(p => ids.Contains(p.Id) &&
            string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase));
    }

    private static string CheckedPath(string filename)
    {
        var path = Path.GetFullPath(filename);
        var version = typeof(BthBuddy.Program).Assembly.GetName().Version?.ToString();
        if (Path.GetFileName(path) != "设备助手.exe" || FileVersionInfo.GetVersionInfo(path).FileVersion != version)
            throw new InvalidOperationException($"Specify a DeviceBuddy {version} executable.");
        return path;
    }

    internal static int NewNotice(string filename)
    {
        var path = CheckedPath(filename);
        using var process = Process.Start(new ProcessStartInfo(path, "--preview new")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (process == null) throw new InvalidOperationException("New device preview failed to start.");
        var target = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id),
            new PropertyCondition(AutomationElement.NameProperty, "刘海消息提示"));
        AutomationElement FindBand() => AutomationElement.RootElement.FindFirst(TreeScope.Children, target);
        try
        {
            var clock = Stopwatch.StartNew();
            AutomationElement band = null;
            while (!process.HasExited && clock.ElapsedMilliseconds < 9000 && (band = FindBand()) == null)
                Thread.Sleep(40);
            if (band == null) throw new InvalidOperationException("No new device prompt.");
            clock.Restart();
            Thread.Sleep(420);
            foreach (var action in new[] { "配对连接", "稍后" })
                if (band.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, action)) == null)
                    throw new InvalidOperationException("Missing action " + action);
            Thread.Sleep(8300);
            if (FindBand() == null) throw new InvalidOperationException("Prompt disappeared early.");
            while (clock.ElapsedMilliseconds < 12000 && FindBand() != null) Thread.Sleep(30);
            var elapsed = clock.ElapsedMilliseconds;
            if (elapsed < 9300 || elapsed >= 12000 || !process.WaitForExit(3000) || process.ExitCode != 0)
                throw new InvalidOperationException($"Unexpected visible duration or preview exit: {elapsed} ms.");
            Console.WriteLine($"PASS  Published new-device prompt disappeared after {elapsed} ms including the exit transition.");
            return 0;
        }
        finally
        {
            if (!process.HasExited) process.CloseMainWindow();
        }
    }

    internal static int Preview(string filename)
    {
        var path = CheckedPath(filename);
        using var preview = Process.Start(new ProcessStartInfo(path, "--preview wallpaper")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (preview == null) throw new InvalidOperationException("Preview failed to start.");
        try
        {
            var target = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, preview.Id),
                new PropertyCondition(AutomationElement.NameProperty, "壁纸设置预览 · 设备助手"));
            var timer = Stopwatch.StartNew();
            AutomationElement cancel = null;
            while (!preview.HasExited && timer.ElapsedMilliseconds < 12000)
            {
                Thread.Sleep(180);
                var window = AutomationElement.RootElement.FindFirst(TreeScope.Children, target);
                if (window == null) continue;
                cancel = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "取消"));
                if (cancel != null && window.FindFirst(TreeScope.Descendants,
                      new PropertyCondition(AutomationElement.NameProperty, "选择浅色壁纸")) != null) break;
            }
            if (cancel == null) throw new InvalidOperationException("Published wallpaper editor did not open.");
            ((InvokePattern)cancel.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            if (!preview.WaitForExit(5000) || preview.ExitCode != 0) throw new InvalidOperationException("Unexpected preview exit.");
            Console.WriteLine("PASS  Published wallpaper preview and exit: " + path);
            return 0;
        }
        finally
        {
            if (!preview.HasExited) preview.CloseMainWindow();
        }
    }

    internal static int Updates(string filename)
    {
        var path = CheckedPath(filename);
        using var running = RunningHost(path);
        var target = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, running.Id),
            new PropertyCondition(AutomationElement.NameProperty, "偏好设置与关于 · 设备助手"));
        AutomationElement Window() => AutomationElement.RootElement.FindFirst(TreeScope.Children, target);
        AutomationElement Named(string name) => Window()?.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, name));
        if (Window() != null) throw new InvalidOperationException("Preferences already open.");
        using var duplicate = Process.Start(new ProcessStartInfo(path, "--settings")
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (!duplicate.WaitForExit(9000) || duplicate.ExitCode != 0) throw new InvalidOperationException();
        try
        {
            var clock = Stopwatch.StartNew();
            bool clicked = false;
            while (clock.ElapsedMilliseconds < 65000)
            {
                Thread.Sleep(250);
                if (Named("自动检查更新") == null) continue;
                if ((clicked && Named("已是最新版本。") != null) || Named("一键更新") != null)
                {
                    // The caption and ToggleSwitch share their accessible name.
                    var option = Window()?.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.NameProperty, "国内下载加速"),
                        new PropertyCondition(AutomationElement.IsTogglePatternAvailableProperty, true)))
                        ?? throw new InvalidOperationException("Download mirror switch not found.");
                    var mirror = (TogglePattern)option.GetCurrentPattern(TogglePattern.Pattern);
                    Console.WriteLine($"PASS  GitHub update UI. Manual={clicked}, available={Named("一键更新") != null}, mirror={mirror.Current.ToggleState}");
                    return 0;
                }
                if (Named("检查更新") is { } check)
                {
                    if (clicked) break;
                    ((InvokePattern)check.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    clicked = true;
                }
            }
            throw new InvalidOperationException("Update UI did not confirm a release.");
        }
        finally
        {
            if (Window() is { } window) ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();
        }
    }

    internal static int Wallpaper(string filename)
    {
        var path = CheckedPath(filename);
        using var running = RunningHost(path);
        var target = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, running.Id),
            new PropertyCondition(AutomationElement.NameProperty, "壁纸设置 · 设备助手"));
        AutomationElement Window() => AutomationElement.RootElement.FindFirst(TreeScope.Children, target);
        AutomationElement Named(string text) => Window()?.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, text));
        void Open()
        {
            using var duplicate = Process.Start(new ProcessStartInfo(path, "--wallpaper")
                { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            if (duplicate == null || !duplicate.WaitForExit(7000) || duplicate.ExitCode != 0)
                throw new InvalidOperationException("Second instance did not exit.");
        }
        if (Window() != null) throw new InvalidOperationException("Existing wallpaper window is in use.");
        Open();
        AutomationElement cancel = null;
        try
        {
            var timeout = Stopwatch.StartNew();
            while (timeout.ElapsedMilliseconds < 9000)
            {
                Thread.Sleep(200);
                cancel = Named("取消");
                if (cancel != null && Named("保存并应用")?.Current.IsEnabled == true) break;
            }
            var window = Window() ?? throw new InvalidOperationException("Settings window missing.");
            var handle = window.Current.NativeWindowHandle;
            foreach (var label in new[] { "选择浅色壁纸", "选择深色壁纸", "切换方式", "图片布局", "互换图片", "保存并应用", "取消" })
                if (Named(label)?.Current.IsEnabled != true) throw new InvalidOperationException("Missing control: " + label);
            Open();
            Thread.Sleep(350);
            if (Window()?.Current.NativeWindowHandle != handle ||
                AutomationElement.RootElement.FindAll(TreeScope.Children, target).Count != 1)
                throw new InvalidOperationException("Wallpaper editor was duplicated.");
            var rect = window.Current.BoundingRectangle;
            Console.WriteLine($"PASS  Wallpaper editor opened twice in PID {running.Id}, one HWND {rect.Width:F0} x {rect.Height:F0}.");
            Console.WriteLine($"Both slots available, originals: {Named("恢复雪山") != null}, " +
                              $"mode: {Named("Windows 深色模式")?.Current.Name ?? Named("Windows 浅色模式")?.Current.Name}.");
        }
        finally
        {
            if (cancel != null) ((InvokePattern)cancel.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }
        Thread.Sleep(600);
        if (running.HasExited || Window() != null) throw new InvalidOperationException("Cancel did not return to tray.");
        return 0;
    }

    internal static int Run(string filename)
    {
        var path = CheckedPath(filename);

        using var running = RunningHost(path);
        var target = new AndCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty, running.Id),
            new PropertyCondition(AutomationElement.NameProperty, "刘海消息提示"));
        AutomationElement Band() => AutomationElement.RootElement.FindFirst(TreeScope.Children, target);
        AutomationElement CloseButton(AutomationElement window) => window?.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                             new PropertyCondition(AutomationElement.NameProperty, "关闭设备列表")));
        if (Band() != null) throw new InvalidOperationException("Existing notice is in use. Try again when idle.");
        using var duplicate = Process.Start(new ProcessStartInfo(path)
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (duplicate == null || !duplicate.WaitForExit(7000) || duplicate.ExitCode != 0)
            throw new InvalidOperationException("Duplicate did not exit.");
        var timeout = Stopwatch.StartNew();
        AutomationElement band = null, close = null;
        while (timeout.ElapsedMilliseconds < 5000 && close == null)
        {
            Thread.Sleep(150);
            band = Band();
            close = CloseButton(band);
        }
        if (close == null) throw new InvalidOperationException("No list in running instance.");
        var bounds = band.Current.BoundingRectangle;
        if (bounds.IsEmpty || bounds.Height < 100) throw new InvalidOperationException("Overview layout missing.");
        var refresh = band.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "立即扫描"));
        if (refresh == null) throw new InvalidOperationException("Missing scan action.");
        ((InvokePattern)close.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Thread.Sleep(700);
        if (running.HasExited || CloseButton(Band()) != null)
            throw new InvalidOperationException("Close did not leave the original instance in tray.");
        Console.WriteLine($"PASS  Second launch exited. Original PID {running.Id} opened a {bounds.Width:F0} x {bounds.Height:F0} list and closed it.");
        return 0;
    }
}
