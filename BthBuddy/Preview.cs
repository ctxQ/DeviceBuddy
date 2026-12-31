using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using DeviceBuddy.Touchpad;
using YolingOS.Avalonia;

namespace BthBuddy;

/// <summary>离线预览。使用真实控件和示例设备，不启动扫描器，不读写自启项，不发起配对。</summary>
internal static class Preview
{
    internal static List<BthDevice> Bluetooth() => new()
    {
        Device("Logi M750", DeviceKind.Mouse, 1, true),
        Device("Studio Buds", DeviceKind.Headphones, 2, true),
        Device("无线键盘 K380", DeviceKind.Keyboard, 3),
        Device("客厅音箱", DeviceKind.Speaker, 4),
        Device("手机", DeviceKind.Phone, 5)
    };

    internal static BthDevice Device(string name, DeviceKind kind, ulong id, bool connected = false) => new()
    {
        Name = name, Kind = kind, Address = id, Connected = connected, IsLe = connected,
        Authenticated = true, Remembered = true, KindText = "蓝牙设备"
    };

    internal static List<SerialDevice> Ports() => new()
    {
        new SerialDevice { Port = "COM7", PortNumber = 7, Chip = "CH340", Vendor = "沁恒 WCH",
            VidPid = "1A86:7523", Description = "USB-SERIAL CH340", InstanceId = "PREVIEW" }
    };

    internal static void Battery(BthDevice d, Action<int> show)
    {
        if (d.Address == 1) show(78);
        if (d.Address == 2) show(16);
    }

    internal static void Run(IClassicDesktopStyleApplicationLifetime app, string[] args)
    {
        var index = Array.FindIndex(args, a => a.Equals("--preview", StringComparison.OrdinalIgnoreCase));
        var mode = index + 1 < args.Length ? args[index + 1].ToLowerInvariant() : "new";
        Theme.SetTheme(args.Contains("--light") || args.Contains("--theme=light") ? ThemeKind.Light : ThemeKind.Dark);
        var queue = NoticeIsland.Desktop;
        var notices = new DeviceNotices(queue, Battery);
        var devices = Bluetooth();
        var ports = Ports();
        TouchpadService pad = null;
        void OpenPad()
        {
            pad ??= new TouchpadService(previewOnly: true);
            pad.Show();
        }
        app.Exit += (_,_) => pad?.Dispose();
        void OpenOverview() => notices.ShowOverview(devices, ports, OpenOverview);
        void Pairing() => notices.ShowNewDevice(Device("Bluetooth Mouse M557", DeviceKind.Mouse, 6), (_, _) => null);
        void Wallpaper()
        {
            var store = new WallpaperStore(WallpaperStore.DefaultFolder);
            var defaults = store.SnowPeak();
            var mode = WindowsMode.Dark;
            var window = new WallpaperWindow(new WallpaperState(defaults ?? WallpaperSettings.Empty, mode, null),
                defaults, edit => System.Threading.Tasks.Task.FromResult(new WallpaperState(edit, mode, null)),
                () => defaults?.Dark.Path, preview: true);
            window.Show();
        }
        var cleanup = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        cleanup.Tick += (_, _) =>
        {
            if (queue.Count == 0 && (pad == null || pad.State == TouchpadState.Off) && !app.Windows.Cast<Window>().Any(w => w.IsVisible))
            {
                cleanup.Stop();
                app.Shutdown();
            }
        };
        Dispatcher.UIThread.Post(() =>
        {
            switch (mode)
            {
                case "tray":
                    var popup = new TrayPopup();
                    popup.Panel.Update(2, 5, 1, false, true);
                    popup.Panel.AutoScan.IsChecked = true;
                    popup.Panel.WallpaperSummary.Text = "跟随系统";
                    popup.Panel.TouchpadButton.Click += (_,_) => { popup.Hide(); OpenPad(); };
                    popup.Panel.TouchpadToggle.Click += (_,_) =>
                        popup.Panel.UpdateTouchpad(popup.Panel.TouchpadToggle.IsChecked==true ? TouchpadState.Remote : TouchpadState.Off);
                    popup.Panel.WallpaperButton.Click += (_, _) => { popup.Hide(); Wallpaper(); };
                    popup.Panel.ListButton.Click += (_, _) => { popup.Hide(); OpenOverview(); };
                    popup.Panel.ScanButton.Click += (_, _) => { popup.Hide(); OpenOverview(); };
                    popup.Panel.ExitButton.Click += (_, _) => app.Shutdown();
                    popup.Open();
                    break;
                case "touchpad": OpenPad(); break;
                case "wallpaper": Wallpaper(); break;
                case "usb": notices.ShowUsbDevice(ports[0]); break;
                case "paired": notices.ShowDeviceState(devices[2], false, (_, _) => null); break;
                case "connected": notices.ShowDeviceState(devices[0], true, null); break;
                case "remembered": notices.ShowRemembered(devices); break;
                case "overview": OpenOverview(); break;
                case "empty": notices.ShowOverview(Array.Empty<BthDevice>(), Array.Empty<SerialDevice>()); break;
                case "stack":
                case "dots":
                    notices.ShowUsbDevice(ports[0]);
                    notices.ShowDeviceState(devices[0], true, null);
                    notices.ShowRemembered(devices);
                    Pairing();
                    break;
                case "island":
                    queue.Show("串口 COM7 已接入", ToastKind.Info, 6000);
                    queue.Show("耳机已连接", ToastKind.Success, 8200);
                    queue.Show("鼠标电量低于 20%", ToastKind.Warning, 10400);
                    queue.Show("设备列表已更新", ToastKind.Info, 12600);
                    break;
                default: Pairing(); break;
            }
            cleanup.Start();
        });
    }
}
