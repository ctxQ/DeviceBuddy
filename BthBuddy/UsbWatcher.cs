using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace BthBuddy
{
    /// <summary>
    /// USB 串口设备的插拔监听。
    ///
    /// 不用 WMI 事件（ManagementEventWatcher 要起 WMI 服务、还挺吃资源），
    /// 直接轮询注册表就够了 —— DeviceScanner 只是读两处注册表键，一次 1~2 毫秒，
    /// 1.5 秒一轮完全不心疼，插上到弹窗最多 1.5 秒。
    ///
    /// 首次扫描只当基线，不弹窗：程序启动前就已经插着的设备不算"新加入"。
    /// </summary>
    internal sealed class UsbWatcher
    {
        private readonly Dispatcher _dispatcher;

        /// <summary>只在 UI 线程读写。</summary>
        private Dictionary<string, SerialDevice> _known = new Dictionary<string, SerialDevice>(StringComparer.OrdinalIgnoreCase);

        /// <summary>同一台设备短时间内反复重枚举时别刷屏。</summary>
        private readonly Dictionary<string, DateTime> _lastToast = new Dictionary<string, DateTime>();

        private CancellationTokenSource _cts;
        private volatile bool _forceScan;

        public UsbWatcher(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            IntervalSeconds = 1.5;
        }

        public double IntervalSeconds { get; set; }

        /// <summary>新插入一台串口设备（UI 线程）。</summary>
        public event Action<SerialDevice> Added;

        /// <summary>设备集合有变化（UI 线程），用于刷新托盘提示。</summary>
        public event Action<List<SerialDevice>> Changed;

        public void Start()
        {
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            Task.Run(() => Loop(token));
        }

        public void Stop()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _cts = null;
            }
        }

        public void ScanNow()
        {
            _forceScan = true;
        }

        private async Task Loop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                _forceScan = false;
                Scan();

                int ms = (int)Math.Max(300, IntervalSeconds * 1000);

                // 分段睡，用户点"立即扫描"时能马上响应
                for (int i = 0; i < ms / 100 && !token.IsCancellationRequested; i++)
                {
                    if (_forceScan) break;
                    try { await Task.Delay(100, token); }
                    catch (TaskCanceledException) { return; }
                }
            }
        }

        private void Scan()
        {
            List<SerialDevice> list;
            try
            {
                // includeNonUsb=false：只要 USB 转串口，主板自带的 COM1 / 蓝牙串口不打扰
                list = DeviceScanner.Enumerate(false);
            }
            catch (Exception ex)
            {
                Program.LogError(ex);
                return;
            }

            try
            {
                _dispatcher.Post(new Action(() => Apply(list)));
            }
            catch (TaskCanceledException)
            {
                // 程序正在退出
            }
        }

        internal void Apply(List<SerialDevice> list)
        {
            var current = new Dictionary<string, SerialDevice>(StringComparer.OrdinalIgnoreCase);
            foreach (SerialDevice d in list) current[d.Key] = d;

            if (!_firstScanDone)
            {
                _firstScanDone = true;
                _known = current;
                Action<List<SerialDevice>> init = Changed;
                if (init != null) init(list);
                ScheduleSelfTestIfRequested();
                return;
            }

            bool changed = current.Count != _known.Count;
            if (!changed)
            {
                foreach (string key in current.Keys)
                {
                    if (!_known.ContainsKey(key)) { changed = true; break; }
                }
            }

            foreach (SerialDevice d in list)
            {
                if (_known.ContainsKey(d.Key)) continue;

                // 少数 CDC 设备在被打开串口时会复位重枚举，端口号甚至可能变，
                // 那样会被误判成"新设备"。同一 InstanceId 20 秒内只提示一次。
                DateTime last;
                if (_lastToast.TryGetValue(d.InstanceId ?? d.Key, out last)
                    && (DateTime.Now - last).TotalSeconds < 20)
                    continue;

                _lastToast[d.InstanceId ?? d.Key] = DateTime.Now;

                Action<SerialDevice> h = Added;
                if (h != null) h(d);
            }

            _known = current;

            if (changed)
            {
                Action<List<SerialDevice>> c = Changed;
                if (c != null) c(list);
            }
        }

        private bool _firstScanDone;

        /// <summary>
        /// 开发自检开关：设置环境变量 BB_FAKE_USB=1 后，首扫完 6 秒会"假装插入"一台 CH340，
        /// 用来在手上没有真实串口设备时验证 监听→弹窗 整条链路。
        /// 不设这个变量时完全不会走到这里，正常使用无影响。
        /// </summary>
        private void ScheduleSelfTestIfRequested()
        {
            if (Environment.GetEnvironmentVariable("BB_FAKE_USB") != "1") return;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();

                var fake = new SerialDevice
                {
                    Port = "COM7",
                    PortNumber = 7,
                    Description = "USB-SERIAL CH340",
                    Chip = "CH340",
                    Vendor = "沁恒 WCH",
                    VidPid = "1A86:7523",
                    InstanceId = @"USB\VID_1A86&PID_7523\SELFTEST",
                };

                // 直接喂给 Apply，等价于下一轮扫描时"多出来一台"
                var list = new List<SerialDevice>(_known.Values) { fake };
                Apply(list);
            };
            timer.Start();
        }

        /// <summary>当前识别到的串口数量，供托盘提示拼接。</summary>
        public int Count
        {
            get { return _known.Count; }
        }
    }
}
