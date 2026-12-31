using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using DeviceBuddy.Touchpad;
using YolingOS.Avalonia;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace BthBuddy
{
    /// <summary>开机自动启动（写 HKCU Run 键，不需要管理员权限）。</summary>
    internal static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "DeviceBuddy";

        internal static string ExePath => Environment.ProcessPath ??
            System.IO.Path.Combine(AppContext.BaseDirectory, "设备助手.exe");

        // 正式版只管理当前副本自己设置的启动项。移动程序后用户可重新打开开关。
        internal static bool Matches(string command, string path) =>
            string.Equals(command?.Trim().Trim('"'), path, StringComparison.OrdinalIgnoreCase);

        internal static bool IsEnabled()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
                return Matches(key?.GetValue(ValueName) as string, ExePath);
            }
            catch (Exception ex) { Program.LogError(ex); return false; }
        }

        internal static void SetEnabled(bool enabled)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                if (enabled) key.SetValue(ValueName, "\"" + ExePath + "\"");
                else if (Matches(key.GetValue(ValueName) as string, ExePath)) key.DeleteValue(ValueName, false);
            }
            catch (Exception ex) { Program.LogError(ex); }
        }
    }

    /// <summary>
    /// 程序主体：托盘图标常驻 + 后台扫描 + 弹窗调度。没有常驻窗口，桌面上不占任何地方。
    /// 一切"看得见"的东西只在新设备出现时才冒出来，几秒后自己消失。
    /// 管理蓝牙、USB 串口，以及按需启动的触摸板遥控。
    /// </summary>
    internal sealed class AppHost : IDisposable
    {
        private Settings _settings;
        private PreferencesWindow _preferences;
        private readonly UpdateService _updates = new();
        private readonly TouchpadService _touchpad = new();
        private bool _pairing;
        private readonly BluetoothWatcher _watcher;
        private readonly UsbWatcher _usb;
        private readonly Dispatcher _dispatcher;
        private readonly HashSet<string> _seen = new HashSet<string>();

        // 同一台设备短时间内可能连着来好几条事件，做个防抖，避免刷屏
        private readonly Dictionary<ulong, DateTime> _lastToastAt = new Dictionary<ulong, DateTime>();
        private List<BthDevice> _lastList = new List<BthDevice>();
        private List<SerialDevice> _usbList = new List<SerialDevice>();

        private WinForms.NotifyIcon _tray;
        private readonly DeviceNotices _notices = new(NoticeIsland.Desktop);
        private readonly WindowsWallpaper _desktop = new();
        private readonly WallpaperService _wallpapers;
        private WallpaperWindow _wallpaperWindow;
        private TrayPopup _popup;
        private volatile bool _disposed;
        private bool _scanning;
        private bool _firstScanDone;
        private bool _errorShown;

        public AppHost(Dispatcher dispatcher, Settings settings)
        {
            _dispatcher = dispatcher;
            _settings = settings;

            _watcher = new BluetoothWatcher(dispatcher);
            _watcher.AutoScan = _settings.AutoScan;
            _watcher.DevicesChanged += OnDevicesChanged;
            _watcher.NewDeviceFound += OnNewDevice;
            _watcher.RememberedFound += OnRemembered;
            _watcher.DeviceConnected += OnDeviceConnected;
            _watcher.ScanningChanged += OnScanning;
            _watcher.ScanFailed += () =>
            {
                _firstScanDone = true;
                OnScanning(false);
                if (!_errorShown) NoticeIsland.Desktop.Show("蓝牙扫描失败，请稍后重试。", ToastKind.Warning);
                _errorShown = true;
            };

            _usb = new UsbWatcher(dispatcher);
            _usb.Added += OnUsbAdded;
            _usb.Changed += OnUsbChanged;

            BuildTray();
            _touchpad.StateChanged += () => _dispatcher.Post(() =>
            {
                if (!_disposed) RefreshTray();
            });
            _touchpad.Notification += message => _dispatcher.Post(() =>
            {
                if (!_disposed) NoticeIsland.Desktop.Show(message, ToastKind.Info, 3600);
            });
            _updates.Found += version =>
            {
                if (_preferences == null)
                    NoticeIsland.Desktop.Show($"设备助手 {version} 可用，右击托盘图标即可查看更新。", ToastKind.Info, 9000);
            };
            _updates.Changed += RefreshUpdateLabel;
            _updates.Schedule(_settings.AutoUpdate);

            _wallpapers = new WallpaperService(new WallpaperStore(WallpaperStore.DefaultFolder), new WindowsColors(), _desktop);
            _wallpapers.Changed += state =>
            {
                if (!_disposed) _dispatcher.InvokeAsync(() =>
                {
                    if (_popup != null) _popup.Panel.WallpaperSummary.Text = state.TrayText;
                    _wallpaperWindow?.Panel.SetSystem(state.SystemMode);
                });
            };
            _wallpapers.Warning += message =>
            {
                if (!_disposed)
                    _dispatcher.InvokeAsync(() => NoticeIsland.Desktop.Show(message, ToastKind.Warning, 6800));
            };
            _wallpapers.Start();

            // 事件驱动：连上的瞬间就能收到，不用等下一轮扫描
            WinBtWatcher.Changed += OnBtStateChanged;
            WinBtWatcher.Start();

            // 单实例锁已经保证不会再开第二个，这里直接开扫
            _watcher.Start();
            _usb.Start();
        }

        // ==================== 托盘 ====================

        private void BuildTray()
        {
            _tray = new WinForms.NotifyIcon
            {
                // 直接复用 exe 自身内嵌的图标，避免把 ico 再打包一份（会白白多出 20 多 KB）
                Icon = LoadAppIcon(),
                Text = "设备助手",
                Visible = true,
            };
            // 双击 = 看汇总列表。数据用 2 秒一轮轮询的缓存，本来就够新，不必再等一次扫描
            _tray.MouseDoubleClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) ShowOverview(); };
            _tray.MouseUp += (_, e) => { if (e.Button == WinForms.MouseButtons.Right) OpenMenu(); };
        }

        /// <summary>弹出汇总面板。重复双击时先把上一张关掉，不叠一摞。</summary>
        internal void ShowOverview()
        {
            try
            {
                _notices.ShowOverview(_lastList, _usbList, ScanNow, _scanning || !_firstScanDone, _watcher.LastError);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        private static Drawing.Icon LoadAppIcon()
        {
            try
            {
                Drawing.Icon ico = Drawing.Icon.ExtractAssociatedIcon(Startup.ExePath);
                if (ico != null) return ico;
            }
            catch
            {
            }
            return Drawing.SystemIcons.Application;
        }

        private void OpenMenu()
        {
            if (_preferences != null) { ShowPreferences(); return; }
            if (_popup == null)
            {
                _popup = new TrayPopup();
                var panel = _popup.Panel;
                panel.ListButton.Click += (_, _) => { _popup.Hide(); ShowOverview(); };
                panel.ScanButton.Click += (_, _) => { _popup.Hide(); ShowOverview(); ScanNow(); };
                panel.AutoScan.Click += (_, _) =>
                {
                    _settings.AutoScan = _watcher.AutoScan = panel.AutoScan.IsChecked == true;
                    _settings.Save();
                };
                panel.AutoStart.Click += (_, _) =>
                {
                    bool requested = panel.AutoStart.IsChecked == true;
                    Startup.SetEnabled(requested);
                    bool actual = Startup.IsEnabled();
                    panel.AutoStart.IsChecked = actual;
                    if (actual != requested)
                        NoticeIsland.Desktop.Show("无法更改开机启动设置", ToastKind.Warning);
                };
                panel.TouchpadButton.Click += (_, _) => { _popup.Hide(); ShowTouchpad(); };
                panel.TouchpadToggle.Click += (_, _) =>
                {
                    if (panel.TouchpadToggle.IsChecked == true) EnableTouchpad();
                    else _touchpad.SetEnabled(false);
                };
                panel.WallpaperButton.Click += (_, _) => { _popup.Hide(); ShowWallpaper(); };
                panel.ThemeChanged += theme =>
                {
                    _settings.Theme = theme;
                    _settings.Save();
                };
                panel.SettingsButton.Click += (_, _) => { _popup.Hide(); ShowPreferences(); };
                panel.ExitButton.Click += (_, _) =>
                {
                    if (_wallpaperWindow?.Panel.IsSaving == true)
                        NoticeIsland.Desktop.Show("正在保存壁纸，请稍后退出。", ToastKind.Info);
                    else DeviceApp.Quit();
                };
            }
            RefreshUpdateLabel();
            _popup.Panel.AutoScan.IsChecked = _settings.AutoScan;
            _popup.Panel.AutoStart.IsChecked = Startup.IsEnabled();
            _popup.Panel.WallpaperSummary.Text = _wallpapers.State.TrayText;
            RefreshTray();
            _popup.Open();
        }

        private void RefreshUpdateLabel()
        {
            if (_popup != null)
                _popup.Panel.SettingsLabel.Text = _updates.Available == null ? "偏好设置与关于" : "设置 · 有新版本";
        }

        internal void ShowTouchpad()
        {
            if (_disposed) return;
            if (_updates.Installing) { ShowPreferences(); return; }
            _touchpad.Show();
        }

        internal void EnableTouchpad()
        {
            if (_disposed || _updates.Installing) return;
            _touchpad.SetEnabled(true);
        }

        internal void ShowPreferences()
        {
            if (_preferences == null)
            {
                _preferences = new PreferencesWindow(_settings, updated =>
                {
                    _settings = updated;
                    _watcher.AutoScan = updated.AutoScan;
                    _updates.Schedule(updated.AutoUpdate);
                }, updates: _updates, blocked: () => _wallpaperWindow != null ? "请先保存或关闭壁纸设置，再更新。" :
                    _pairing ? "请先完成蓝牙配对，再更新。" : null);
                _preferences.Closed += (_, _) => { _preferences = null; };
                _preferences.Show();
            }
            if (_preferences.WindowState == WindowState.Minimized)
                _preferences.WindowState = WindowState.Normal;
            _preferences.Activate();
        }

        internal void ShowWallpaper()
        {
            if (_updates.Installing) { ShowPreferences(); return; }
            if (_wallpaperWindow == null)
            {
                _wallpaperWindow = new WallpaperWindow(_wallpapers.State, _wallpapers.Store.SnowPeak(),
                    _wallpapers.SaveAsync, () => _desktop.Read().Path);
                _wallpaperWindow.Closed += (_, _) => _wallpaperWindow = null;
                _wallpaperWindow.Show();
            }
            if (_wallpaperWindow.WindowState == WindowState.Minimized)
                _wallpaperWindow.WindowState = WindowState.Normal;
            _wallpaperWindow.Activate();
        }

        private void ScanNow()
        {
            if (_scanning) return;
            _watcher.ScanNow();
            _usb.ScanNow();
            OnScanning(true);
        }

        private void SetTrayText(string text)
        {
            try
            {
                // NotifyIcon.Text 上限 63 个字符，超了会直接抛异常
                if (text.Length > 63) text = text.Substring(0, 63);
                _tray.Text = text;
            }
            catch
            {
            }
        }

        // ==================== 扫描回调 ====================

        private void OnNewDevice(BthDevice device)
        {
            try
            {
                // 发现新设备时询问一次，10 秒内未操作则关闭，不发起配对。
                if (_settings.NotifyNew) _notices.ShowNewDevice(device, OnPaired);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        private void OnRemembered(List<BthDevice> devices)
        {
            try
            {
                // 首扫：已经配对过的一把梭，汇总成一张卡片，12 秒后自己走
                if (_settings.Summary) _notices.ShowRemembered(devices);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        private void OnDeviceConnected(BthDevice device)
        {
            try
            {
                // 已经配对过的设备重新连上（比如手动断开再接一次）
                ShowConnectedToast(device);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        // ==================== 事件驱动：设备连上/断开 ====================

        /// <summary>WinRT 的 DeviceWatcher 回调，可能在任意线程。</summary>
        private void OnBtStateChanged(WinBtWatcher.StateChange ch)
        {
            if (!ch.Connected) return; // 只关心"连上了"，断开不打扰

            try
            {
                _dispatcher.Post(new Action(() =>
                {
                    // 首扫还没跑完时先不弹，让首扫的汇总卡片统一负责，避免一次蹦好几张
                    if (!_firstScanDone) return;

                    BthDevice d = _lastList.FirstOrDefault(x => x.Address == ch.Address);

                    if (d == null)
                    {
                        d = new BthDevice
                        {
                            Address = ch.Address,
                            Remembered = true,
                            Authenticated = true,
                            IsLe = ch.IsLe,
                            Kind = DeviceKind.Unknown,
                            KindText = "蓝牙设备",
                        };
                        BluetoothApi.ApplyCategory(d, ch.Category);
                    }

                    d.Connected = true;
                    if (!string.IsNullOrWhiteSpace(ch.Name)) d.Name = ch.Name;

                    ShowConnectedToast(d);
                }));
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        /// <summary>
        /// 弹"已连接"卡片。同一台设备 10 秒内只弹一次 —— 一次连接变化会在
        /// 三条通道上同时冒出来（全量 watcher 的 Updated、连接状态 watcher 的 Added、
        /// 2 秒一次的轮询），不防抖的话一次变化会蹦出三张一样的卡片。
        /// 同时这也挡住了 BLE 输入设备空闲休眠后自动唤醒造成的反复提示。
        /// </summary>
        private void ShowConnectedToast(BthDevice device)
        {
            if (!_settings.NotifyConnected) return;
            DateTime last;
            if (_lastToastAt.TryGetValue(device.Address, out last) && (DateTime.Now - last).TotalSeconds < 10)
                return;

            _lastToastAt[device.Address] = DateTime.Now;

            SetTrayText("设备助手 · 蓝牙已连接 " + device.DisplayName);
            _notices.ShowDeviceState(device, true, OnPaired);
        }

        private void OnDevicesChanged(List<BthDevice> list)
        {
            try
            {
                _lastList = list;
                if (!_firstScanDone)
                {
                    // 首扫的已配对设备统一交给 OnRemembered 汇总，这里只登记不弹窗，
                    // 否则十几台设备会同时蹦十几张卡片
                    foreach (BthDevice d in list) _seen.Add(d.Key);
                    _firstScanDone = true;
                    RefreshTray();
                    return;
                }

                // 会话里第一次冒出来的已配对设备（首扫之后才进入范围的）
                foreach (BthDevice d in list.Where(x => x.Remembered && !_seen.Contains(x.Key)).ToList())
                {
                    _seen.Add(d.Key);

                    if (d.Connected) ShowConnectedToast(d);   // 走防抖，避免和 watcher 事件重复
                    else if (_settings.NotifyConnected) _notices.ShowDeviceState(d, false, OnPaired);
                }

                RefreshTray();

                if (string.IsNullOrEmpty(_watcher.LastError)) _errorShown = false;
                else if (!_errorShown && !_watcher.SuppressWarning)
                {
                    _errorShown = true;
                    NoticeIsland.Desktop.Show(_watcher.LastError, ToastKind.Warning, 6000);
                }
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        private void OnScanning(bool scanning)
        {
            _scanning = scanning;
            RefreshTray();
        }

        // ==================== USB 串口 ====================

        private void OnUsbAdded(SerialDevice device)
        {
            try
            {
                SetTrayText("设备助手 · 已接入 " + device.Port + "（" + device.Chip + "）");
                if (_settings.NotifyUsb) _notices.ShowUsbDevice(device);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        private void OnUsbChanged(List<SerialDevice> list)
        {
            try
            {
                _usbList = list;
                RefreshTray();
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
            }
        }

        // ==================== 托盘文案 ====================

        /// <summary>蓝牙和串口两边共用一行托盘提示，任何一边有变化就整行重算。</summary>
        private void RefreshTray()
        {
            int online = _lastList.Count(d => d.Connected);
            string pad = _touchpad.State switch
            {
                TouchpadState.Remote => " · 触摸板遥控中",
                TouchpadState.Trial => " · 独立试触中",
                _ => ""
            };
            SetTrayText((_scanning ? "设备助手 · 正在搜索附近蓝牙设备…" :
                $"设备助手 · 蓝牙 {online}/{_lastList.Count} · 串口 {_usbList.Count}") + pad);
            _popup?.Panel.UpdateTouchpad(_touchpad.State);
            _popup?.Panel.Update(online, _lastList.Count, _usbList.Count, _scanning, _firstScanDone);
            _notices.UpdateOverview(_lastList, _usbList, _scanning || !_firstScanDone, _watcher.LastError);
        }

        /// <summary>用户在弹窗里点了「配对连接」。</summary>
        private string OnPaired(BthDevice device, IntPtr ownerHwnd)
        {
            // BLE 设备不在经典设备表里，BluetoothAuthenticateDeviceEx 对它无效，
            // 这类设备的连接由系统蓝牙栈管，直接把用户送到设置页最省事
            if (device.IsLe)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth")
                    {
                        UseShellExecute = true
                    });
                    return null;
                }
                catch (Exception ex)
                {
                    Program.LogError(ex);
                    return "无法打开蓝牙设置";
                }
            }

            string error;
            if (_updates.Installing) return "正在更新，请稍后配对。";
            bool ok;
            _pairing = true;
            try { ok = BluetoothApi.Pair(ownerHwnd, device, out error); }
            finally { _pairing = false; }

            if (ok)
            {
                _seen.Add(device.Key);
                SetTrayText("设备助手 · 已配对 " + device.DisplayName);
                // 配对和连接是两个状态。连接事件或轮询确认后才显示已连接。
                _notices.ShowDeviceState(device, device.Connected, null);
                _watcher.ScanNow();
                return null;
            }

            return error ?? "配对失败";
        }

        public void Dispose()
        {
            _disposed = true;
            _touchpad.Dispose();
            _updates.Dispose();
            _wallpapers.Dispose();
            try
            {
                WinBtWatcher.Changed -= OnBtStateChanged;
                WinBtWatcher.Stop();
            }
            catch
            {
            }

            try
            {
                _watcher.Stop();
            }
            catch
            {
            }

            try
            {
                _usb.Stop();
            }
            catch
            {
            }

            try
            {
                if (_tray != null)
                {
                    _tray.Visible = false;
                    var icon = _tray.Icon;
                    _tray.Dispose();
                    icon?.Dispose();
                    _tray = null;
                }
            }
            catch
            {
            }
        }
    }
}
