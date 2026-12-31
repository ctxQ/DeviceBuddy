using YolingOS.Avalonia;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace BthBuddy
{
    internal static class Program
    {
        internal static void LogError(Exception ex,
            [System.Runtime.CompilerServices.CallerMemberName] string source = "") =>
            DiagnosticLog.Write(DiagnosticLog.Describe(ex, source));

        internal static void LogDiagnostic(string message) => DiagnosticLog.Write(message);

        [STAThread]
        private static void Main(string[] args)
        {
            // A restoration helper never opens the tray, starts scans or joins
            // the main DeviceBuddy instance.
            if (args is ["--pad-recovery", ..] && DeviceBuddy.Touchpad.TouchpadService.HandleRecovery(args)) return;
            if (args is ["--apply-update"])
            {
                UpdateInstaller.RunHelper();
                return;
            }
            // 在 Avalonia 和 NotifyIcon 创建第一个窗口前统一启用每显示器 DPI。
            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
#if DEBUG
            if (args != null && args.Any(a => string.Equals(a, "--dump", StringComparison.OrdinalIgnoreCase)))
            {
                Dump(args);
                return;
            }

#endif
            if (args != null && args.Any(a => string.Equals(a, "--preview", StringComparison.OrdinalIgnoreCase)))
            {
                DeviceApp.Start(app => Preview.Run(app, args));
                return;
            }

#if DEBUG
            if (args != null && args.Any(a => string.Equals(a, "--watch", StringComparison.OrdinalIgnoreCase)))
            {
                DeviceApp.Start(app => RunWatch(app, args));
                return;
            }

            if (args != null && args.Any(a => string.Equals(a, "--connsel", StringComparison.OrdinalIgnoreCase)))
            {
                RunConnSelector(args);
                return;
            }

            if (args != null && args.Any(a => string.Equals(a, "--watchpoll", StringComparison.OrdinalIgnoreCase)))
            {
                DeviceApp.Start(app => RunWatchPoll(app, args));
                return;
            }

#endif
            // 单实例：开机自启 + 手动双击很容易双开，两个实例各自 inquiry
            // 会互相抢适配器，弹窗也会变成双份。
            using var show = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset,
                @"Local\DeviceBuddy_ShowOverview", out bool newSession);
            bool wallpaper = args?.Any(a => a.Equals("--wallpaper", StringComparison.OrdinalIgnoreCase)) == true;
            using var editWallpaper = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset,
                @"Local\DeviceBuddy_Wallpaper");
            bool preferences = args?.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase)) == true;
            using var editPreferences = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset,
                @"Local\DeviceBuddy_Preferences");
            bool touchpad = args?.Contains("--touchpad", StringComparer.OrdinalIgnoreCase) == true;
            bool startRemote = args?.Contains("--touchpad-on", StringComparer.OrdinalIgnoreCase) == true;
            using var editTouchpad = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset,
                @"Local\DeviceBuddy_Touchpad");
            // 已启动的旧版使用全局互斥量。仅在本会话也有旧版事件时提示，避免干扰其他登录用户。
            if (!newSession && System.Threading.Mutex.TryOpenExisting(@"Global\DeviceBuddy_SingleInstance", out var legacy))
            {
                legacy.Dispose();
                System.Windows.Forms.MessageBox.Show("请先从托盘退出旧版设备助手，然后再启动新版。",
                    "设备助手", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                return;
            }
            using (var mutex = new System.Threading.Mutex(true, @"Local\DeviceBuddy_SingleInstance", out bool created))
            {
                // 用户再次双击程序时让托盘实例展示列表，保持扫描线程与通知队列唯一。
                if (!created) { (wallpaper ? editWallpaper : preferences ? editPreferences :
                    touchpad || startRemote ? editTouchpad : show).Set(); return; }

                DeviceApp.Start(app =>
                {
                    var settings = Settings.Load();
                    Theme.SetTheme(settings.Theme);
                    AppHost host = null;
                    PreferencesWindow welcome = null;
                    void Begin(Settings choices)
                    {
                        host = new AppHost(Dispatcher.UIThread, choices);
                        Dispatcher.UIThread.Post(() => UpdateInstaller.Confirm(args));
                        if (choices.TouchpadOnStart || (startRemote && welcome == null))
                            Dispatcher.UIThread.Post(host.EnableTouchpad);
                        if (wallpaper) Dispatcher.UIThread.Post(host.ShowWallpaper);
                        else if (touchpad) Dispatcher.UIThread.Post(host.ShowTouchpad);
                        else if (preferences && welcome == null) Dispatcher.UIThread.Post(host.ShowPreferences);
                        else if (welcome != null) Dispatcher.UIThread.Post(host.ShowOverview);
                    }

                    System.Threading.RegisteredWaitHandle Listen(System.Threading.EventWaitHandle signal, Action<AppHost> action) =>
                        System.Threading.ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (host != null) action(host);
                                else if (welcome != null)
                                {
                                    welcome.WindowState = Avalonia.Controls.WindowState.Normal;
                                    welcome.Activate();
                                }
                            }), null, System.Threading.Timeout.Infinite, false);
                    var listener = Listen(show, h => h.ShowOverview());
                    var editor = Listen(editWallpaper, h => h.ShowWallpaper());
                    var options = Listen(editPreferences, h => h.ShowPreferences());
                    var gestures = Listen(editTouchpad, h => h.ShowTouchpad());
                    app.Exit += (_, _) =>
                    {
                        listener.Unregister(null);
                        editor.Unregister(null);
                        options.Unregister(null);
                        gestures.Unregister(null);
                        host?.Dispose();
                    };
                    if (settings.FirstRun)
                    {
                        welcome = new PreferencesWindow(settings, Begin);
                        welcome.Closed += (_, _) =>
                        {
                            welcome = null;
                            if (host == null) Dispatcher.UIThread.Post(DeviceApp.Quit);
                        };
                        welcome.Show();
                    }
                    else Begin(settings);
                });
            }
        }

#if DEBUG
        /// <summary>
        /// 监听诊断：把 WinRT 的每一条设备状态事件落到文件，用来确认"断开再连"能不能被实时捕获。
        /// 用法：BthBuddy.exe --watch &lt;out.txt&gt; [秒数]
        /// </summary>
        private static void RunWatch(IClassicDesktopStyleApplicationLifetime app, string[] args)
        {
            string outPath = args.FirstOrDefault(a => a.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                             ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "btwatch.txt");

            int seconds = 20;
            foreach (string a in args)
            {
                int n;
                if (int.TryParse(a, out n) && n > 0 && n <= 300) seconds = n;
            }

            try
            {
                System.IO.File.WriteAllText(outPath, "");
            }
            catch
            {
            }


            WinBtWatcher.Changed += ch =>
            {
                string line = DateTime.Now.ToString("HH:mm:ss.fff")
                              + "  " + string.Format("{0:X12}", ch.Address)
                              + "  conn=" + (ch.Connected ? "Y" : "-")
                              + "  le=" + (ch.IsLe ? "Y" : "-")
                              + "  src=" + (ch.FromConnSelector ? "conn" : "full")
                              + "  name=" + (ch.Name ?? "")
                              + "  cat=" + (ch.Category ?? "");
                try
                {
                    System.IO.File.AppendAllText(outPath, line + Environment.NewLine);
                }
                catch
                {
                }
            };

            WinBtWatcher.Start();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                WinBtWatcher.Stop();
                app.Shutdown();
            };
            timer.Start();

        }

        /// <summary>
        /// 自检："只匹配已连接"的选择器到底圈中了哪几台。
        /// 这个集合必须等于当前真正连着的设备数，多一台少一台都说明判据有问题。
        /// </summary>
        private static void RunConnSelector(string[] args)
        {
            string outPath = args.FirstOrDefault(a => a.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                             ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bthconn.txt");

            var sb = new StringBuilder();
            foreach (string line in WinBtWatcher.ProbeConnectedSelector()) sb.AppendLine(line);
            System.IO.File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
        }

        /// <summary>
        /// 轮询通道诊断：每轮把"已连接集合"落盘，集合一变就标 ★。
        /// 用法：BthBuddy.exe --watchpoll &lt;out.txt&gt; [秒数]
        /// 用户手动断开再连时跑一遍，就能看出轮询到底有没有看见这次变化。
        /// </summary>
        private static void RunWatchPoll(IClassicDesktopStyleApplicationLifetime app, string[] args)
        {
            string outPath = args.FirstOrDefault(a => a.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                             ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "btpoll.txt");

            int seconds = 45;
            foreach (string a in args)
            {
                int n;
                if (int.TryParse(a, out n) && n > 0 && n <= 600) seconds = n;
            }

            try
            {
                System.IO.File.WriteAllText(outPath, "");
            }
            catch
            {
            }

            var watcher = new BluetoothWatcher(Dispatcher.UIThread) { ScanIntervalSeconds = 2 };
            string prevSet = null;

            watcher.DevicesChanged += list =>
            {
                string set = string.Join(",", list.Where(x => x.Connected)
                                                  .Select(x => x.AddressText).OrderBy(x => x).ToArray());

                string line = DateTime.Now.ToString("HH:mm:ss.fff")
                              + "  共" + list.Count + "台  已连接[" + set + "]";

                if (prevSet != null && set != prevSet) line = "★ " + line + "   ← 变化 (上一轮[" + prevSet + "])";
                prevSet = set;

                try
                {
                    System.IO.File.AppendAllText(outPath, line + Environment.NewLine);
                }
                catch
                {
                }
            };

            watcher.Start();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                watcher.Stop();
                app.Shutdown();
            };
            timer.Start();

        }

        /// <summary>命令行自检：把枚举结果写到文件，方便在没有 UI 的情况下核对底层是否正常。</summary>
        private static void Dump(string[] args)
        {
            string outPath = args.FirstOrDefault(a => a.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                             ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bthdump.txt");
            bool inquiry = args.Any(a => string.Equals(a, "--inquiry", StringComparison.OrdinalIgnoreCase));

            var sb = new StringBuilder();
            string radio = BluetoothApi.GetRadioName();
            sb.AppendLine("适配器: " + (radio ?? "(无)"));

            string error;
            DateTime t0 = DateTime.Now;
            List<BthDevice> list = BluetoothApi.Enumerate(inquiry, 6, out error);
            sb.AppendLine("inquiry=" + inquiry + "  耗时 " + (DateTime.Now - t0).TotalSeconds.ToString("0.0") + "s  错误=" + (error ?? "无"));
            sb.AppendLine("设备数: " + list.Count);

            foreach (BthDevice d in list.OrderByDescending(x => x.Connected).ThenBy(x => x.DisplayName))
            {
                sb.AppendLine(string.Format(
                    "  {0,-30} {1}  {2,-8} COD=0x{3:X6} conn={4} remembered={5} auth={6}",
                    d.DisplayName, d.AddressText, d.KindText, d.ClassOfDevice,
                    d.Connected ? "Y" : "-", d.Remembered ? "Y" : "-", d.Authenticated ? "Y" : "-"));
            }

            System.IO.File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
        }
#endif
    }
}
