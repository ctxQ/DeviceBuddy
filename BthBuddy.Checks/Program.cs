using System.IO;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BthBuddy;
using YolingOS.Avalonia;

internal static partial class Checks
{
    private static int _checks;
    private static string _folder;
    private static readonly double[] Scales = { 1, 1.25, 1.5, 2 };

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--touchpad-panel", var image]) return CheckPadPanel(image);
            if (args is ["--verify-update-package", var zip]) return CheckUpdatePackage(zip);
            if (args is ["--rehearse-update", var original, var localPackage]) return CheckUpdatePackage(localPackage,original);
            if (args is ["--github"]) return CheckRelease();
            if (args is ["--github-download"]) return DownloadAndVerifyRelease();
            if (args is ["--mirror-download"]) return DownloadAndVerifyRelease(true);
            if (args is ["--installed-updates", var installed]) return InstalledChecks.Updates(installed);
            if (args is ["--installed", var path]) return InstalledChecks.Run(path);
            if (args is ["--installed-wallpaper", var exe]) return InstalledChecks.Wallpaper(exe);
            if (args is ["--preview-package", var package]) return InstalledChecks.Preview(package);
            if (args is ["--preview-new", var application]) return InstalledChecks.NewNotice(application);
            if (args.Contains("--test-window") || args.Contains("--desktop"))
                AppBuilder.Configure<DeviceApp>().UsePlatformDetect().SetupWithoutStarting();
            else
                AppBuilder.Configure<DeviceApp>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var app = Application.Current;
            Theme.SetTheme(ThemeKind.Dark);
            if (args is ["--check-seed", var seed])
            {
                var store = new WallpaperStore(seed);
                var pair = store.Load();
                Check(pair == store.SnowPeak() && pair.Rule == WallpaperRule.FollowSystem &&
                    pair.Layout == WallpaperLayout.Keep, "initial settings match the seed");
                foreach (var picture in new[] { pair.Light, pair.Dark })
                {
                    var data = WallpaperPreview.Read(picture.Path);
                    Console.WriteLine($"{picture.Name}: {data.Width} x {data.Height}");
                }
                Console.WriteLine("PASS  Initial photos and settings");
                return 0;
            }
            if (args.Contains("--desktop")) return CheckDesktop(app);
            if (args.Contains("--new-timeout")) return VerifyNewDeviceTimeout();
            if (args.Contains("--probe")) return Probe();
            if (args.Contains("--probe-wallpaper")) return ProbeWallpaper();
            if (args.Contains("--test-colors")) return VerifyRegistryNotifications();
            if (args.Length > 0 && args[0] == "--test-window")
                return VerifyLiveEditor(app, WallpaperPhotos(args.Skip(1).FirstOrDefault()));
            _folder = args.FirstOrDefault() ?? "review";
            _photos = WallpaperPhotos(args.Skip(1).FirstOrDefault());
            Directory.CreateDirectory(_folder);
            FluidMotion.ReduceMotion = true;
            var library = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(NoticeIsland).Assembly.Location);
            Check(library.FileVersion == "2.0.0.0" && app.FindResource(app.ActualThemeVariant, "Brand.Accent") != null, "YolingOS.Avalonia 2.0.0 loaded");
            foreach (var theme in Enum.GetValues<ThemeKind>())
            {
                Theme.SetTheme(theme);
                Review(theme);
                ReviewWallpaper(theme);
                ReviewPreferences(theme);
                VerifyDensities(app);
            }
            VerifyUpdates();
            VerifyUsbEvents();
            VerifyBluetoothRetry();
            VerifyWallpaperFiles();
            VerifyWallpaperService();
            Console.WriteLine($"PASS  {_checks} device UI checks");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        ++_checks;
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static void Wait(int ms)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < ms) { Pump(); Thread.Sleep(5); }
        Pump();
    }

    private static Window _sample;
    private static void Layout(Control control, double width)
    {
        if (_sample == null)
        {
            _sample = new Window { Classes = { "yoling" }, Height = 1100, ShowInTaskbar = false,
                SizeToContent = SizeToContent.Height, Width = width };
            _sample.Show();
        }
        _sample.Width = width;
        _sample.Content = control;
        Pump();
        for (int i = 0; i < 3; i++)
        {
            control.Measure(new Size(width, double.PositiveInfinity));
            control.Arrange(new Rect(0, 0, width, control.DesiredSize.Height));
            Pump();
        }
    }

    private static IEnumerable<T> Find<T>(Visual root) where T : Visual => root.GetVisualDescendants().OfType<T>();

    private static void Click(Button button)
    {
        Check(button.IsEnabled, "button disabled " + button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static void Save(Control view, double scale, string name)
    {
        Check(view.Bounds.Width > 0 && view.Bounds.Height > 0, "empty " + name);
        var size = PixelSize.FromSize(view.Bounds.Size, scale);
        using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bmp.Render(view);
        bmp.Save(Path.Combine(_folder, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static void Review(ThemeKind theme)
    {
        var host = new IslandHost();
        Layout(host, 640);
        var queue = host.Notices;
        int reads = 0, scans = 0, attempts = 0;
        var ui = new DeviceNotices(queue, (d, show) => { reads++; Preview.Battery(d, show); });
        var devices = Preview.Bluetooth();
        var ports = Preview.Ports();
        void Capture(string name)
        {
            Layout(host, 640);
            var surface = Find<IslandSurface>(host).Single();
            Check(surface.Bounds.Width >= 256 && surface.Bounds.Height >= 24, "island geometry");
            Check(Find<Icon>(surface).All(i => i.FindResource("Icon." + i.Kind) != null), "icon keys " + name);
            foreach (var scale in Scales) Save(surface, scale, $"{theme}-{name}-{scale * 100}");
        }
        ui.ShowUsbDevice(ports[0]);
        Capture("usb");
        ui.ShowDeviceState(devices[0], true, null);
        Capture("connected");
        Check(Find<TextBlock>(host).Any(t => t.Text == "78%"), "normal battery");
        var summary = ui.ShowRemembered(devices);
        var prompt = ui.ShowNewDevice(Preview.Device("Bluetooth Mouse M557", DeviceKind.Mouse, 6),
            (_, _) => ++attempts == 1 ? "请重试" : null);
        Capture("new");
        var accept = Find<Button>(prompt.Content).Single(b => b.Content is "配对连接");
        Check(accept.Classes.Contains("primary"), "YolingOS primary action");
        Click(accept);
        Until(() => attempts == 1 && accept.Content is "重试", "retry after failure");
        Click(accept);
        Until(() => attempts == 2 && summary.IsActive && !prompt.IsAlive, "success dismisses prompt");
        var overview = ui.ShowOverview(devices, ports, () => scans++);
        var panel = (OverviewPanel)overview.Content;
        Capture("overview");
        Check(panel.Online.Children.Count == 2 && panel.Paired.Children.Count == 3 &&
              panel.Ports.Children.Count == 1 && !panel.Paired.IsVisible, "overview groups");
        Check(Find<TextBlock>(panel).Any(t => t.Text == "16%"), "low battery");
        panel.Disclosure.IsChecked = true;
        Capture("expanded");
        Click(panel.RefreshButton);
        Check(scans == 1 && panel.Paired.IsVisible, "refresh and expand");
        int before = reads;
        ui.UpdateOverview(devices, ports, true, null);
        Check(!panel.RefreshButton.IsEnabled && panel.Paired.IsVisible && reads == before, "scanning");
        ui.UpdateOverview(devices, ports, false, null);
        Check(panel.RefreshButton.IsEnabled && reads == before, "no repeated GATT reads");
        var many = Enumerable.Range(1, 40).Select(i => Preview.Device(new string('长', 32) + i, DeviceKind.Mouse, (ulong)i)).ToList();
        ui.UpdateOverview(many, Enumerable.Repeat(ports[0], 15).ToList(), false, null);
        Capture("long");
        Check(panel.BluetoothScroll.Extent.Height > panel.BluetoothScroll.Viewport.Height &&
              panel.UsbScroll.Extent.Height > panel.UsbScroll.Viewport.Height, "long lists scroll");
        ui.UpdateOverview([], [], false, null);
        Capture("empty");
        Check(panel.EmptyBluetooth.IsVisible && panel.EmptySerial.IsVisible, "empty list");
        ui.UpdateOverview([], ports, false, "蓝牙暂不可用");
        Check(panel.Message.IsVisible && panel.Ports.Children.Count == 1, "USB independent of Bluetooth");
        var replacement = ui.ShowOverview(devices, ports);
        Check(!overview.IsAlive && replacement.IsActive, "replace overview");
        Click(((OverviewPanel)replacement.Content).CloseButton);
        Check(!replacement.IsAlive && summary.IsActive, "restore previous notice");
        queue.CloseAll();

        var tray = new TrayPanel();
        Check(tray.TouchpadToggle.IsChecked == false && tray.TouchpadButton.Focusable, "touchpad opt-in with a separate panel button");
        tray.Update(2, 5, 1, false, true);
        tray.AutoScan.IsChecked = true;
        tray.WallpaperSummary.Text = "跟随系统";
        Layout(tray, 336);
        foreach (var scale in Scales) Save(tray, scale, $"{theme}-tray-{scale * 100}");
        Check(tray.ScanButton.Bounds.Height == 42 && tray.WallpaperSummary.Bounds.Width > 38, "tray geometry");
        tray.UpdateTouchpad(DeviceBuddy.Touchpad.TouchpadState.Starting);
        Check(!tray.TouchpadToggle.IsEnabled, "no second activation while touchpad starts");
        tray.UpdateTouchpad(DeviceBuddy.Touchpad.TouchpadState.Remote);
        Layout(tray,336);
        Check(tray.TouchpadToggle.IsEnabled && tray.TouchpadToggle.IsChecked == true &&
              tray.TouchpadSummary.Text=="已开启" && tray.TouchpadButton.Bounds.Width>190, "tray reflects background remote");
        Save(tray,1.5,$"{theme}-tray-remote-150");
        tray.UpdateTouchpad(DeviceBuddy.Touchpad.TouchpadState.Trial);
        Check(tray.TouchpadSummary.Text=="试触中" && tray.TouchpadToggle.IsChecked==true,"trial mode can also be stopped from the tray");
        tray.UpdateTouchpad(DeviceBuddy.Touchpad.TouchpadState.Off);
        tray.Update(2, 5, 1, true, true);
        Check(!tray.ScanButton.IsEnabled, "single scan");
        Click(tray.ThemeButton);
        Check(Theme.CurrentKind() != theme, "switch theme");
        Click(tray.ThemeButton);
        Check(Theme.CurrentKind() == theme, "restore theme");
    }

    private static void VerifyDensities(Application app)
    {
        try
        {
            foreach (var density in Enum.GetValues<InterfaceDensity>())
            {
                Theme.SetDensity(app.Resources, density);
                var height = density switch { InterfaceDensity.Compact => 34, InterfaceDensity.Spacious => 50, _ => 42 };
                var tray = new TrayPanel();
                tray.Update(1, 13, 0, false, true);
                Layout(tray, 336);
                var glass = Find<GlassBorder>(tray).Single();
                glass.EnhanceContrast = true;
                Pump();
                Check(tray.ListButton.Bounds.Height == height && tray.ScanButton.Bounds.Height == height,
                    $"tray density {density}");
                Check(tray.ThemeButton.Focusable && tray.ListButton.Focusable &&
                    !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(tray.ThemeButton)),
                    "keyboard focus and action names");
                var panel = new WallpaperPanel(new(WallpaperSettings.Empty, WindowsMode.Light, null),
                    null, _ => throw new InvalidOperationException(), () => null);
                Layout(panel, 704);
                Check(panel.Apply.Bounds.Height == height && panel.Rule.Bounds.Height == height,
                    $"editor density {density}");
            }
        }
        finally { Theme.SetDensity(app.Resources, InterfaceDensity.Standard); }
    }

    private static void VerifyBluetoothRetry()
    {
        var logs = new List<string>();
        var limited = new BluetoothScan([], "枚举失败，错误码 1238", 1238);
        var fallback = limited with { Devices = Preview.Bluetooth() };
        var ok = new BluetoothScan(Preview.Bluetooth(), null, 0);
        var other = new BluetoothScan([], "未找到蓝牙适配器", 0);
        int calls = 0;
        BluetoothScan Attempt(BluetoothScan a, BluetoothScan b)
        {
            calls = 0;
            return BluetoothScan.WithRetry(true, () => ++calls == 1 ? a : b, CancellationToken.None,
                logs.Add, delayMs: 0).GetAwaiter().GetResult();
        }
        Check(Attempt(ok, limited) == ok && calls == 1, "successful inquiry never retried");
        Check(Attempt(other, ok) == other && calls == 1, "unrelated failure unchanged");
        Check(Attempt(limited, ok) == ok && calls == 2 && logs.Count == 2, "single retry recovered");
        var partial = Attempt(fallback, limited);
        Check(partial.IsLimited && !partial.KeepPrevious && partial.Devices.Count == 5 &&
              !partial.Error.Contains("1238") && calls == 2, "fallback and plain language warning");
        Check(Attempt(limited, limited).KeepPrevious && calls == 2, "do not clear the last list");
        using var cancel = new CancellationTokenSource();
        var attempt = BluetoothScan.WithRetry(false, () => limited, cancel.Token, logs.Add);
        cancel.Cancel();
        try { attempt.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        Check(attempt.IsCanceled, "stop interrupts pending retry");
    }

    private static void VerifyUsbEvents()
    {
        var host = new IslandHost();
        Layout(host, 640);
        var ui = new DeviceNotices(host.Notices, Preview.Battery);
        var watcher = new UsbWatcher(Dispatcher.UIThread);
        int added = 0, changes = 0;
        watcher.Added += device => { added++; ui.ShowUsbDevice(device); };
        watcher.Changed += _ => changes++;
        var initial = Preview.Ports();
        watcher.Apply(initial);
        Check(changes == 1 && added == 0, "USB startup baseline stays silent");
        watcher.Apply(new List<SerialDevice>());
        Check(changes == 2 && added == 0, "unplug");
        watcher.Apply(initial);
        Layout(host, 640);
        Check(changes == 3 && added == 1 && host.Notices.Active?.IconKind == "Usb", "USB insertion to real notice");
        watcher.Apply(initial);
        Check(changes == 3 && added == 1, "same scan has no effect");
        watcher.Apply(new List<SerialDevice>());
        watcher.Apply(initial);
        Check(changes == 5 && added == 1, "re-enumeration debounce");
        host.Notices.CloseAll();
    }

    private static int Probe()
    {
        var bt = BluetoothApi.Enumerate(false, 0, out var error);
        var winrt = WinBt.Query();
        var ports = DeviceScanner.Enumerate(false);
        WinBtWatcher.Start();
        try { Wait(1500); }
        finally { WinBtWatcher.Stop(); }
        Console.WriteLine($"Passive enumeration: Bluetooth={bt.Count}, WinRT={winrt.Items.Count}, USB={ports.Count}, " +
                          $"Bluetooth status={error ?? "OK"}, WinRT status={winrt.Error ?? "OK"}");
        return winrt.Error == null ? 0 : 1;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    private static int CheckDesktop(Application app)
    {
        var queue = NoticeIsland.Desktop;
        try
        {
            var ui = new DeviceNotices(queue, Preview.Battery);
            var first = ui.ShowUsbDevice(Preview.Ports()[0]);
            var list = ui.ShowOverview(Preview.Bluetooth(), Preview.Ports(), () => { });
            Wait(450);
            var window = (Window)TopLevel.GetTopLevel(list.Content);
            Check(window.Title == "刘海消息提示" && (GetWindowLong(list.OwnerHandle, -20) & 32) == 0,
                "interactive notification accepts input");
            var area = window.Screens.Primary.WorkingArea;
            Check(list.OwnerHandle != IntPtr.Zero && first.OwnerHandle == IntPtr.Zero, "active notification HWND");
            Check(window.Topmost && window.IsVisible && !window.ShowActivated, "non-activating topmost");
            Check(Math.Abs(window.Position.X + window.Bounds.Width * window.RenderScaling / 2 - area.Center.X) < 3
                && window.Position.Y == area.Y, "centered on top edge");
            list.Close();
            Wait(200);
            Check((GetWindowLong(first.OwnerHandle, -20) & 32) != 0, "single passive notice passes clicks through");
            Check(first.IsActive, "restores previous card");
            first.Close();
            Check(queue.Count == 0 && !window.IsVisible, "desktop released");
            var tray = new TrayPopup();
            tray.Panel.Update(2, 5, 1, false, true);
            tray.Open();
            Wait(300);
            Check(tray.IsVisible && tray.Bounds.Height > 260 && tray.Bounds.Width >= 336, "tray popup opens");
            tray.Hide();
            tray.Open();
            Wait(200);
            Check(tray.IsVisible && tray.Panel.ListButton.IsEnabled, "tray reopens");
            tray.Close();
            Console.WriteLine($"PASS  {_checks} desktop checks.");
            return 0;
        }
        finally { queue.CloseAll(); }
    }
}
